using Npgsql;
using SupermercadoERP.Application.Compras;

namespace SupermercadoERP.Infrastructure.Repositories;

public class CompraRepository : ICompraRepository
{
    private readonly string _connectionString;

    public CompraRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<List<CompraResumenDto>> ObtenerRecientesAsync(int limite = 50)
    {
        var lista = new List<CompraResumenDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT c.id, c.proveedor_id, p.razon_social, c.numero_comprobante, c.total, c.creado_en
            FROM compras c
            INNER JOIN proveedores p ON p.id = c.proveedor_id
            ORDER BY c.id DESC
            LIMIT @limite;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("limite", Math.Clamp(limite, 1, 200));

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lista.Add(new CompraResumenDto(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetDecimal(4),
                reader.GetFieldValue<DateTimeOffset>(5)
            ));
        }

        return lista;
    }

    public async Task<long> RegistrarCompraAsync(RegistrarCompraDto dto)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var total = dto.Items.Sum(i => i.Cantidad * i.CostoUnitario);

        const string sqlCompra = """
            INSERT INTO compras (sucursal_id, proveedor_id, usuario_id, numero_comprobante, total, observaciones, fecha_vencimiento, pagada, monto_pagado)
            VALUES (@sucursal_id, @proveedor_id, @usuario_id, @numero_comprobante, @total, @observaciones, @fecha_vencimiento, @pagada, @monto_pagado)
            RETURNING id;
            """;

        await using var cmdCompra = new NpgsqlCommand(sqlCompra, conn, tx);
        cmdCompra.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
        cmdCompra.Parameters.AddWithValue("proveedor_id", dto.ProveedorId);
        cmdCompra.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
        cmdCompra.Parameters.AddWithValue("numero_comprobante", (object?)dto.NumeroComprobante?.Trim() ?? DBNull.Value);
        cmdCompra.Parameters.AddWithValue("total", total);
        cmdCompra.Parameters.AddWithValue("observaciones", (object?)dto.Observaciones?.Trim() ?? DBNull.Value);
        cmdCompra.Parameters.Add("fecha_vencimiento", NpgsqlTypes.NpgsqlDbType.Date).Value =
            dto.FechaVencimiento.HasValue ? dto.FechaVencimiento.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value;
        cmdCompra.Parameters.AddWithValue("pagada", !dto.EsCuentaCorriente);
        cmdCompra.Parameters.AddWithValue("monto_pagado", dto.EsCuentaCorriente ? 0m : total);

        var compraId = Convert.ToInt64(await cmdCompra.ExecuteScalarAsync());

        if (dto.EsCuentaCorriente && total > 0m)
        {
            decimal saldoAnt;
            await using (var cmdSaldo = new NpgsqlCommand(
                "SELECT COALESCE(saldo_actual, 0) FROM public.proveedores WHERE id = @pid FOR UPDATE;", conn, tx))
            {
                cmdSaldo.Parameters.AddWithValue("pid", dto.ProveedorId);
                saldoAnt = Convert.ToDecimal(await cmdSaldo.ExecuteScalarAsync() ?? 0m);
            }

            var saldoPost = saldoAnt + total;
            await using (var cmdUpdProv = new NpgsqlCommand(
                "UPDATE public.proveedores SET saldo_actual = @s WHERE id = @pid;", conn, tx))
            {
                cmdUpdProv.Parameters.AddWithValue("s", saldoPost);
                cmdUpdProv.Parameters.AddWithValue("pid", dto.ProveedorId);
                await cmdUpdProv.ExecuteNonQueryAsync();
            }

            await using var cmdMovProv = new NpgsqlCommand("""
                INSERT INTO public.movimientos_proveedor
                    (proveedor_id, compra_id, usuario_id, medio_pago, tipo, monto, saldo_anterior, saldo_posterior, comprobante, observaciones)
                VALUES
                    (@pid, @cid, @uid, 'CUENTA_CORRIENTE', 'COMPRA', @monto, @sa, @sp, @comp, @obs);
                """, conn, tx);
            cmdMovProv.Parameters.AddWithValue("pid", dto.ProveedorId);
            cmdMovProv.Parameters.AddWithValue("cid", compraId);
            cmdMovProv.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdMovProv.Parameters.AddWithValue("monto", total);
            cmdMovProv.Parameters.AddWithValue("sa", saldoAnt);
            cmdMovProv.Parameters.AddWithValue("sp", saldoPost);
            cmdMovProv.Parameters.AddWithValue("comp", (object?)dto.NumeroComprobante?.Trim() ?? DBNull.Value);
            cmdMovProv.Parameters.AddWithValue("obs", (object?)dto.Observaciones?.Trim() ?? $"Compra #{compraId}");
            await cmdMovProv.ExecuteNonQueryAsync();
        }

        const string sqlDetalle = """
            INSERT INTO compra_detalles (compra_id, producto_id, cantidad, costo_unitario, subtotal)
            VALUES (@compra_id, @producto_id, @cantidad, @costo_unitario, @subtotal);
            """;

        const string sqlMovimiento = """
            INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
            VALUES (@sucursal_id, @producto_id, @usuario_id, 'COMPRA', @cantidad, @referencia_id, @motivo);
            """;

        const string sqlStock = """
            INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
            VALUES (@sucursal_id, @producto_id, @cantidad, now())
            ON CONFLICT (sucursal_id, producto_id)
            DO UPDATE SET cantidad = stock.cantidad + @cantidad,
                          actualizado_en = now();
            """;

        const string sqlCosto = """
            UPDATE productos
            SET precio_costo = @costo_unitario,
                costo_actual = @costo_unitario,
                precio_venta = COALESCE(@nuevo_precio_venta, precio_venta),
                actualizado_en = now()
            WHERE id = @producto_id;
            """;

        foreach (var item in dto.Items)
        {
            if (item.NuevoPrecioVenta.HasValue && item.NuevoPrecioVenta.Value <= 0m)
                throw new InvalidOperationException($"El nuevo precio de venta del producto #{item.ProductoId} debe ser mayor a cero.");

            var subtotal = item.Cantidad * item.CostoUnitario;

            await using var cmdDet = new NpgsqlCommand(sqlDetalle, conn, tx);
            cmdDet.Parameters.AddWithValue("compra_id", compraId);
            cmdDet.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdDet.Parameters.AddWithValue("cantidad", item.Cantidad);
            cmdDet.Parameters.AddWithValue("costo_unitario", item.CostoUnitario);
            cmdDet.Parameters.AddWithValue("subtotal", subtotal);
            await cmdDet.ExecuteNonQueryAsync();

            await using var cmdMov = new NpgsqlCommand(sqlMovimiento, conn, tx);
            cmdMov.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
            cmdMov.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdMov.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdMov.Parameters.AddWithValue("cantidad", item.Cantidad);
            cmdMov.Parameters.AddWithValue("referencia_id", compraId);
            cmdMov.Parameters.AddWithValue("motivo", $"Compra #{compraId}");
            await cmdMov.ExecuteNonQueryAsync();

            await using var cmdStock = new NpgsqlCommand(sqlStock, conn, tx);
            cmdStock.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
            cmdStock.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdStock.Parameters.AddWithValue("cantidad", item.Cantidad);
            await cmdStock.ExecuteNonQueryAsync();

            await using var cmdCosto = new NpgsqlCommand(sqlCosto, conn, tx);
            cmdCosto.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdCosto.Parameters.AddWithValue("costo_unitario", item.CostoUnitario);
            cmdCosto.Parameters.Add(new NpgsqlParameter("nuevo_precio_venta", NpgsqlTypes.NpgsqlDbType.Numeric)
            {
                Value = item.NuevoPrecioVenta.HasValue ? item.NuevoPrecioVenta.Value : DBNull.Value
            });
            await cmdCosto.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return compraId;
    }

    public async Task<List<AlertaMargenCompraDto>> EvaluarAlertasMargenAsync(IEnumerable<long> productoIds)
    {
        var ids = productoIds.Distinct().ToArray();
        var alertas = new List<AlertaMargenCompraDto>();
        if (ids.Length == 0) return alertas;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT id, descripcion, GREATEST(costo_actual, precio_costo) AS costo, precio_venta
            FROM public.productos
            WHERE id = ANY(@ids)
              AND GREATEST(costo_actual, precio_costo) > 0
              AND precio_venta <= GREATEST(costo_actual, precio_costo)
            ORDER BY descripcion;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("ids", ids);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            alertas.Add(new AlertaMargenCompraDto(
                r.GetInt64(0),
                r.GetString(1),
                r.GetDecimal(2),
                r.GetDecimal(3)));
        }

        return alertas;
    }
}
