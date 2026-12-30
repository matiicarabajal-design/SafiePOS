using Npgsql;
using SupermercadoERP.Application.Recepcion;

namespace SupermercadoERP.Infrastructure.Repositories;

public class RecepcionRepository : IRecepcionRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public RecepcionRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<ProductoRecepcionDto?> BuscarPorCodigoAsync(string codigo, long sucursalId = 1)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT p.id, p.codigo_barras, p.descripcion, COALESCE(p.marca, ''),
                   GREATEST(COALESCE(p.costo_actual, 0), COALESCE(p.precio_costo, 0)),
                   COALESCE(p.iva_porcentaje, 21),
                   COALESCE(p.impuesto_provincial_porcentaje, 0),
                   COALESCE(p.margen_porcentaje, 0),
                   p.precio_venta,
                   COALESCE(s.cantidad, 0),
                   p.categoria_id,
                   COALESCE(p.unidad_medida, 'UN'),
                   COALESCE(p.stock_minimo, 0)
            FROM productos p
            LEFT JOIN stock s ON s.producto_id = p.id AND s.sucursal_id = @sucursal_id
            LEFT JOIN producto_codigos_alternativos a ON a.producto_id = p.id
            WHERE LOWER(p.codigo_barras) = LOWER(@cod) OR LOWER(a.codigo_barras) = LOWER(@cod)
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("cod", codigo);
        cmd.Parameters.AddWithValue("sucursal_id", sucursalId);

        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return null;

        return new ProductoRecepcionDto(
            r.GetInt64(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetDecimal(4),
            r.GetDecimal(5),
            r.GetDecimal(6),
            r.GetDecimal(7),
            r.GetDecimal(8),
            r.GetDecimal(9),
            r.IsDBNull(10) ? null : Convert.ToInt64(r.GetValue(10)),
            r.GetString(11),
            r.GetDecimal(12)
        );
    }

    public async Task<string?> GenerarCodigoInternoEan13Async()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        var rng = Random.Shared;

        for (int intento = 0; intento < 20; intento++)
        {
            var base12 = "200" + rng.Next(100_000_000, 999_999_999);
            var ean13 = base12 + CalcularDigitoEan13(base12);

            await using var cmd = new NpgsqlCommand("SELECT 1 FROM productos WHERE codigo_barras = @c LIMIT 1;", conn);
            cmd.Parameters.AddWithValue("c", ean13);
            var existe = await cmd.ExecuteScalarAsync();
            if (existe is null)
                return ean13;
        }

        return null;
    }

    public async Task<RegistrarRecepcionResultadoDto> RegistrarAsync(RegistrarRecepcionDto req, long usuarioId)
    {
        var codigo = req.CodigoBarras.Trim();
        var desc = req.Descripcion.Trim();
        var marca = string.IsNullOrWhiteSpace(req.Marca) ? null : req.Marca.Trim();
        var unidad = string.IsNullOrWhiteSpace(req.UnidadMedida) ? null : req.UnidadMedida.Trim().ToUpperInvariant();
        long? catSolicitada = req.CategoriaId is > 0 ? req.CategoriaId : null;
        var sucursalId = req.SucursalId > 0 ? req.SucursalId : 1;

        var ivaEfectivo = req.AplicarIva ? Math.Max(0m, req.IvaPorcentaje) : 0m;
        var costoConImpuestos = req.CostoUnitario * (1m + (ivaEfectivo / 100m) + (req.ImpuestoProvincialPorcentaje / 100m));
        var precioVenta = Math.Round(costoConImpuestos * (1m + (req.MargenPorcentaje / 100m)), 2, MidpointRounding.AwayFromZero);

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long productoId;
        bool esNuevo;

        await using (var cmdFind = new NpgsqlCommand("SELECT id FROM productos WHERE codigo_barras = @c FOR UPDATE;", conn, tx))
        {
            cmdFind.Parameters.AddWithValue("c", codigo);
            var existing = await cmdFind.ExecuteScalarAsync();
            if (existing is not null && existing != DBNull.Value)
            {
                productoId = Convert.ToInt64(existing);
                esNuevo = false;

                const string sqlUpd = """
                    UPDATE productos
                    SET descripcion = @desc,
                        marca = COALESCE(@marca, marca),
                        categoria_id = COALESCE(@cat, categoria_id),
                        unidad_medida = COALESCE(@umed, unidad_medida),
                        stock_minimo = COALESCE(@smin, stock_minimo),
                        costo_actual = @costo,
                        precio_costo = @costo,
                        iva_porcentaje = @iva,
                        impuesto_provincial_porcentaje = @imp_prov,
                        margen_porcentaje = @margen,
                        precio_venta = @pv,
                        activo = true,
                        actualizado_en = now()
                    WHERE id = @id;
                    """;
                await using var cmdUpd = new NpgsqlCommand(sqlUpd, conn, tx);
                cmdUpd.Parameters.AddWithValue("desc", desc);
                cmdUpd.Parameters.AddWithValue("marca", (object?)marca ?? DBNull.Value);
                cmdUpd.Parameters.AddWithValue("cat", (object?)catSolicitada ?? DBNull.Value);
                cmdUpd.Parameters.AddWithValue("umed", (object?)unidad ?? DBNull.Value);
                cmdUpd.Parameters.AddWithValue("smin", (object?)req.StockMinimo ?? DBNull.Value);
                cmdUpd.Parameters.AddWithValue("costo", req.CostoUnitario);
                cmdUpd.Parameters.AddWithValue("iva", ivaEfectivo);
                cmdUpd.Parameters.AddWithValue("imp_prov", req.ImpuestoProvincialPorcentaje);
                cmdUpd.Parameters.AddWithValue("margen", req.MargenPorcentaje);
                cmdUpd.Parameters.AddWithValue("pv", precioVenta);
                cmdUpd.Parameters.AddWithValue("id", productoId);
                await cmdUpd.ExecuteNonQueryAsync();
            }
            else
            {
                esNuevo = true;
                long? catId = catSolicitada;
                if (!catId.HasValue)
                {
                    await using var cmdCat = new NpgsqlCommand("SELECT id FROM categorias ORDER BY id ASC LIMIT 1;", conn, tx);
                    var firstCat = await cmdCat.ExecuteScalarAsync();
                    if (firstCat is not null && firstCat != DBNull.Value)
                    {
                        catId = Convert.ToInt64(firstCat);
                    }
                    else
                    {
                        await using var cmdNewCat = new NpgsqlCommand(
                            "INSERT INTO categorias (nombre) VALUES ('General') RETURNING id;", conn, tx);
                        catId = Convert.ToInt64(await cmdNewCat.ExecuteScalarAsync());
                    }
                }

                const string sqlIns = """
                    INSERT INTO productos
                        (categoria_id, codigo_barras, descripcion, marca, unidad_medida,
                         costo_actual, precio_costo, iva_porcentaje, impuesto_provincial_porcentaje,
                         margen_porcentaje, precio_venta, stock_minimo, activo)
                    VALUES
                        (@cat, @cod, @desc, @marca, @umed,
                         @costo, @costo, @iva, @imp_prov,
                         @margen, @pv, @smin, true)
                    RETURNING id;
                    """;
                await using var cmdIns = new NpgsqlCommand(sqlIns, conn, tx);
                cmdIns.Parameters.AddWithValue("cat", catId.Value);
                cmdIns.Parameters.AddWithValue("cod", codigo);
                cmdIns.Parameters.AddWithValue("desc", desc);
                cmdIns.Parameters.AddWithValue("marca", (object?)marca ?? DBNull.Value);
                cmdIns.Parameters.AddWithValue("umed", unidad ?? "UN");
                cmdIns.Parameters.AddWithValue("costo", req.CostoUnitario);
                cmdIns.Parameters.AddWithValue("iva", ivaEfectivo);
                cmdIns.Parameters.AddWithValue("imp_prov", req.ImpuestoProvincialPorcentaje);
                cmdIns.Parameters.AddWithValue("margen", req.MargenPorcentaje);
                cmdIns.Parameters.AddWithValue("pv", precioVenta);
                cmdIns.Parameters.AddWithValue("smin", req.StockMinimo ?? 0m);
                productoId = Convert.ToInt64(await cmdIns.ExecuteScalarAsync());
            }
        }

        if (req.CantidadRecibida > 0)
        {
            const string sqlStock = """
                INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
                VALUES (@sucursal_id, @pid, @cant, now())
                ON CONFLICT (sucursal_id, producto_id)
                DO UPDATE SET cantidad = stock.cantidad + @cant,
                              actualizado_en = now();
                """;
            await using (var cmdStock = new NpgsqlCommand(sqlStock, conn, tx))
            {
                cmdStock.Parameters.AddWithValue("sucursal_id", sucursalId);
                cmdStock.Parameters.AddWithValue("pid", productoId);
                cmdStock.Parameters.AddWithValue("cant", req.CantidadRecibida);
                await cmdStock.ExecuteNonQueryAsync();
            }

            const string sqlMov = """
                INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
                VALUES (@sucursal_id, @pid, @uid, 'COMPRA', @cant, NULL, @motivo);
                """;
            await using (var cmdMov = new NpgsqlCommand(sqlMov, conn, tx))
            {
                cmdMov.Parameters.AddWithValue("sucursal_id", sucursalId);
                cmdMov.Parameters.AddWithValue("pid", productoId);
                cmdMov.Parameters.AddWithValue("uid", usuarioId);
                cmdMov.Parameters.AddWithValue("cant", req.CantidadRecibida);
                cmdMov.Parameters.AddWithValue("motivo", $"Recepción rápida (Costo: ${req.CostoUnitario:N2}, IVA: {ivaEfectivo:0.##}%, Imp.Prov: {req.ImpuestoProvincialPorcentaje:0.##}%, Margen: {req.MargenPorcentaje:0.##}%)");
                await cmdMov.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();

        var accion = esNuevo ? "creado" : "actualizado";
        var sufijoStock = req.CantidadRecibida > 0
            ? $" Stock sumado: +{req.CantidadRecibida:0.###}."
            : " Sin ingreso de stock.";
        return new RegistrarRecepcionResultadoDto(
            productoId,
            codigo,
            precioVenta,
            esNuevo,
            $"Producto {accion} ({codigo}). Precio de venta: $ {precioVenta:N2}.{sufijoStock}"
        );
    }

    public static int CalcularDigitoEan13(string base12)
    {
        int suma = 0;
        for (int i = 0; i < 12; i++)
        {
            int d = base12[i] - '0';
            suma += (i % 2 == 0) ? d : d * 3;
        }
        return (10 - (suma % 10)) % 10;
    }
}
