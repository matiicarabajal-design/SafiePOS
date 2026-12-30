using Npgsql;
using SupermercadoERP.Application.Inventario;

namespace SupermercadoERP.Infrastructure.Repositories;

public class InventarioRepository : IInventarioRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public InventarioRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<InventarioFisicoDto?> ObtenerAbiertoAsync(long sucursalId = 1)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            SELECT i.id, i.sucursal_id, i.usuario_id, u.username, i.estado, i.observaciones,
                   i.total_diferencia_valor, i.creado_en, i.aplicado_en
            FROM public.inventarios_fisicos i
            INNER JOIN public.usuarios u ON u.id = i.usuario_id
            WHERE i.sucursal_id = @suc AND i.estado = 'ABIERTO'
            ORDER BY i.id DESC
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("suc", sucursalId > 0 ? sucursalId : 1);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        var inv = LeerCabecera(r);
        await r.CloseAsync();
        var items = await CargarItemsAsync(conn, inv.Id);
        return inv with { Items = items, TotalDiferenciaValor = items.Sum(x => x.DiferenciaValor) };
    }

    public async Task<List<InventarioFisicoDto>> ListarRecientesAsync(int limite = 20)
    {
        var lista = new List<InventarioFisicoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            SELECT i.id, i.sucursal_id, i.usuario_id, u.username, i.estado, i.observaciones,
                   i.total_diferencia_valor, i.creado_en, i.aplicado_en
            FROM public.inventarios_fisicos i
            INNER JOIN public.usuarios u ON u.id = i.usuario_id
            ORDER BY i.id DESC
            LIMIT @lim;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 100));
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            lista.Add(LeerCabecera(r));

        return lista;
    }

    public async Task<InventarioFisicoDto> AbrirAsync(long sucursalId, long usuarioId, string? observaciones)
    {
        var suc = sucursalId > 0 ? sucursalId : 1;
        var existente = await ObtenerAbiertoAsync(suc);
        if (existente is not null)
            return existente;

        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            INSERT INTO public.inventarios_fisicos (sucursal_id, usuario_id, estado, observaciones)
            VALUES (@suc, @uid, 'ABIERTO', @obs)
            RETURNING id;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("suc", suc);
        cmd.Parameters.AddWithValue("uid", usuarioId);
        cmd.Parameters.AddWithValue("obs", string.IsNullOrWhiteSpace(observaciones) ? DBNull.Value : observaciones.Trim());
        _ = await cmd.ExecuteScalarAsync();

        return (await ObtenerAbiertoAsync(suc))!;
    }

    public async Task<InventarioFisicoDto> RegistrarConteoAsync(long inventarioId, RegistrarConteoItemDto dto)
    {
        if (dto.CantidadContada < 0m)
            throw new InvalidOperationException("La cantidad contada no puede ser negativa.");

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long sucursalId;
        await using (var cmdInv = new NpgsqlCommand(
            "SELECT sucursal_id, estado FROM public.inventarios_fisicos WHERE id = @id FOR UPDATE;", conn, tx))
        {
            cmdInv.Parameters.AddWithValue("id", inventarioId);
            await using var r = await cmdInv.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                throw new KeyNotFoundException($"No existe el inventario físico #{inventarioId}.");
            if (r.GetString(1) != "ABIERTO")
                throw new InvalidOperationException("El inventario ya no está abierto.");
            sucursalId = r.GetInt64(0);
        }

        // Resolver producto por ID o código de barras (principal o alternativo)
        long productoId;
        decimal costoUnitario;
        if (dto.ProductoId.HasValue && dto.ProductoId.Value > 0)
        {
            await using var cmdP = new NpgsqlCommand(
                "SELECT id, COALESCE(NULLIF(costo_actual, 0), precio_costo, 0) FROM public.productos WHERE id = @id;", conn, tx);
            cmdP.Parameters.AddWithValue("id", dto.ProductoId.Value);
            await using var rp = await cmdP.ExecuteReaderAsync();
            if (!await rp.ReadAsync())
                throw new KeyNotFoundException($"No existe el producto #{dto.ProductoId.Value}.");
            productoId = rp.GetInt64(0);
            costoUnitario = rp.GetDecimal(1);
        }
        else if (!string.IsNullOrWhiteSpace(dto.CodigoBarras))
        {
            const string sqlFind = """
                SELECT p.id, COALESCE(NULLIF(p.costo_actual, 0), p.precio_costo, 0)
                FROM public.productos p
                LEFT JOIN public.producto_codigos_alternativos a ON a.producto_id = p.id
                WHERE LOWER(p.codigo_barras) = LOWER(@cod) OR LOWER(a.codigo_barras) = LOWER(@cod)
                LIMIT 1;
                """;
            await using var cmdP = new NpgsqlCommand(sqlFind, conn, tx);
            cmdP.Parameters.AddWithValue("cod", dto.CodigoBarras.Trim());
            await using var rp = await cmdP.ExecuteReaderAsync();
            if (!await rp.ReadAsync())
                throw new KeyNotFoundException($"No se encontró ningún producto con código '{dto.CodigoBarras}'.");
            productoId = rp.GetInt64(0);
            costoUnitario = rp.GetDecimal(1);
        }
        else
        {
            throw new InvalidOperationException("Indicá un producto o código de barras para contar.");
        }

        decimal stockTeorico = 0m;
        await using (var cmdSt = new NpgsqlCommand(
            "SELECT COALESCE(cantidad, 0) FROM public.stock WHERE sucursal_id = @suc AND producto_id = @pid;", conn, tx))
        {
            cmdSt.Parameters.AddWithValue("suc", sucursalId);
            cmdSt.Parameters.AddWithValue("pid", productoId);
            var stObj = await cmdSt.ExecuteScalarAsync();
            if (stObj is not null && stObj != DBNull.Value)
                stockTeorico = Convert.ToDecimal(stObj);
        }

        var sqlUpsert = dto.Sumar
            ? """
              INSERT INTO public.inventario_fisico_items (inventario_id, producto_id, stock_teorico, stock_contado, costo_unitario)
              VALUES (@inv, @pid, @teo, @cont, @costo)
              ON CONFLICT (inventario_id, producto_id)
              DO UPDATE SET stock_contado = inventario_fisico_items.stock_contado + @cont,
                            stock_teorico = @teo,
                            costo_unitario = @costo,
                            actualizado_en = NOW();
              """
            : """
              INSERT INTO public.inventario_fisico_items (inventario_id, producto_id, stock_teorico, stock_contado, costo_unitario)
              VALUES (@inv, @pid, @teo, @cont, @costo)
              ON CONFLICT (inventario_id, producto_id)
              DO UPDATE SET stock_contado = @cont,
                            stock_teorico = @teo,
                            costo_unitario = @costo,
                            actualizado_en = NOW();
              """;

        await using (var cmdUp = new NpgsqlCommand(sqlUpsert, conn, tx))
        {
            cmdUp.Parameters.AddWithValue("inv", inventarioId);
            cmdUp.Parameters.AddWithValue("pid", productoId);
            cmdUp.Parameters.AddWithValue("teo", stockTeorico);
            cmdUp.Parameters.AddWithValue("cont", dto.CantidadContada);
            cmdUp.Parameters.AddWithValue("costo", costoUnitario);
            await cmdUp.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return (await ObtenerAbiertoAsync(sucursalId))!;
    }

    public async Task<AplicarInventarioResultadoDto> AplicarAsync(long inventarioId, long usuarioId)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long sucursalId;
        await using (var cmdInv = new NpgsqlCommand(
            "SELECT sucursal_id, estado FROM public.inventarios_fisicos WHERE id = @id FOR UPDATE;", conn, tx))
        {
            cmdInv.Parameters.AddWithValue("id", inventarioId);
            await using var r = await cmdInv.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                throw new KeyNotFoundException($"No existe el inventario físico #{inventarioId}.");
            if (r.GetString(1) != "ABIERTO")
                throw new InvalidOperationException("El inventario ya fue aplicado o cancelado.");
            sucursalId = r.GetInt64(0);
        }

        var items = new List<(long ProductoId, decimal Contado, decimal Costo)>();
        await using (var cmdIt = new NpgsqlCommand(
            "SELECT producto_id, stock_contado, costo_unitario FROM public.inventario_fisico_items WHERE inventario_id = @id ORDER BY producto_id ASC;", conn, tx))
        {
            cmdIt.Parameters.AddWithValue("id", inventarioId);
            await using var r = await cmdIt.ExecuteReaderAsync();
            while (await r.ReadAsync())
                items.Add((r.GetInt64(0), r.GetDecimal(1), r.GetDecimal(2)));
        }

        if (items.Count == 0)
            throw new InvalidOperationException("El inventario no tiene productos contados para aplicar.");

        int ajustados = 0;
        decimal difValorTotal = 0m;

        foreach (var (productoId, contado, costo) in items)
        {
            decimal teoricoActual = 0m;
            await using (var cmdSt = new NpgsqlCommand(
                "SELECT cantidad FROM public.stock WHERE sucursal_id = @suc AND producto_id = @pid FOR UPDATE;", conn, tx))
            {
                cmdSt.Parameters.AddWithValue("suc", sucursalId);
                cmdSt.Parameters.AddWithValue("pid", productoId);
                var stObj = await cmdSt.ExecuteScalarAsync();
                if (stObj is not null && stObj != DBNull.Value)
                    teoricoActual = Convert.ToDecimal(stObj);
            }

            var diff = contado - teoricoActual;
            var diffValor = Math.Round(diff * costo, 2, MidpointRounding.AwayFromZero);
            difValorTotal += diffValor;

            // Actualizar snapshot teórico final en el ítem
            await using (var cmdUpItem = new NpgsqlCommand(
                "UPDATE public.inventario_fisico_items SET stock_teorico = @teo, actualizado_en = NOW() WHERE inventario_id = @inv AND producto_id = @pid;", conn, tx))
            {
                cmdUpItem.Parameters.AddWithValue("teo", teoricoActual);
                cmdUpItem.Parameters.AddWithValue("inv", inventarioId);
                cmdUpItem.Parameters.AddWithValue("pid", productoId);
                await cmdUpItem.ExecuteNonQueryAsync();
            }

            if (diff == 0m) continue;

            ajustados++;
            await using (var cmdStock = new NpgsqlCommand("""
                INSERT INTO public.stock (sucursal_id, producto_id, cantidad, actualizado_en)
                VALUES (@suc, @pid, @cont, NOW())
                ON CONFLICT (sucursal_id, producto_id)
                DO UPDATE SET cantidad = @cont, actualizado_en = NOW();
                """, conn, tx))
            {
                cmdStock.Parameters.AddWithValue("suc", sucursalId);
                cmdStock.Parameters.AddWithValue("pid", productoId);
                cmdStock.Parameters.AddWithValue("cont", contado);
                await cmdStock.ExecuteNonQueryAsync();
            }

            var tipoMov = diff < 0m ? "MERMA" : "AJUSTE";
            await using (var cmdMov = new NpgsqlCommand("""
                INSERT INTO public.movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
                VALUES (@suc, @pid, @uid, @tipo, @cant, @ref, @motivo);
                """, conn, tx))
            {
                cmdMov.Parameters.AddWithValue("suc", sucursalId);
                cmdMov.Parameters.AddWithValue("pid", productoId);
                cmdMov.Parameters.AddWithValue("uid", usuarioId);
                cmdMov.Parameters.AddWithValue("tipo", tipoMov);
                cmdMov.Parameters.AddWithValue("cant", Math.Abs(diff));
                cmdMov.Parameters.AddWithValue("ref", inventarioId);
                cmdMov.Parameters.AddWithValue("motivo", $"Inventario físico #{inventarioId} ({teoricoActual:0.###} -> {contado:0.###}, dif ${diffValor:N2})");
                await cmdMov.ExecuteNonQueryAsync();
            }
        }

        await using (var cmdFin = new NpgsqlCommand("""
            UPDATE public.inventarios_fisicos
            SET estado = 'APLICADO',
                total_diferencia_valor = @dif,
                aplicado_en = NOW(),
                aplicado_por = @uid
            WHERE id = @id;
            """, conn, tx))
        {
            cmdFin.Parameters.AddWithValue("dif", difValorTotal);
            cmdFin.Parameters.AddWithValue("uid", usuarioId);
            cmdFin.Parameters.AddWithValue("id", inventarioId);
            await cmdFin.ExecuteNonQueryAsync();
        }

        await using (var cmdAud = new NpgsqlCommand("""
            INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle)
            VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'ADMIN'), 'INVENTARIO_APLICADO', 'INVENTARIO', @id, @det);
            """, conn, tx))
        {
            cmdAud.Parameters.AddWithValue("uid", usuarioId);
            cmdAud.Parameters.AddWithValue("id", inventarioId.ToString());
            cmdAud.Parameters.AddWithValue("det", $"Ajustados {ajustados} producto(s). Diferencia valorizada: ${difValorTotal:N2}");
            await cmdAud.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return new AplicarInventarioResultadoDto(
            inventarioId,
            ajustados,
            difValorTotal,
            $"Inventario #{inventarioId} aplicado: {ajustados} ajuste(s), diferencia valorizada ${difValorTotal:N2}.");
    }

    public async Task<bool> CancelarAsync(long inventarioId)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.inventarios_fisicos SET estado = 'CANCELADO' WHERE id = @id AND estado = 'ABIERTO';", conn);
        cmd.Parameters.AddWithValue("id", inventarioId);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    private static InventarioFisicoDto LeerCabecera(NpgsqlDataReader r) => new(
        r.GetInt64(0),
        r.GetInt64(1),
        r.GetInt64(2),
        r.GetString(3),
        r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.GetDecimal(6),
        r.GetFieldValue<DateTimeOffset>(7),
        r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
        new List<InventarioFisicoItemDto>()
    );

    private static async Task<List<InventarioFisicoItemDto>> CargarItemsAsync(NpgsqlConnection conn, long inventarioId)
    {
        var items = new List<InventarioFisicoItemDto>();
        const string sql = """
            SELECT it.id, it.producto_id, COALESCE(p.codigo_barras, ''), p.descripcion,
                   it.stock_teorico, it.stock_contado, it.costo_unitario, it.diferencia, it.diferencia_valor
            FROM public.inventario_fisico_items it
            INNER JOIN public.productos p ON p.id = it.producto_id
            WHERE it.inventario_id = @inv
            ORDER BY it.actualizado_en DESC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("inv", inventarioId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            items.Add(new InventarioFisicoItemDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                r.GetDecimal(8)
            ));
        }

        return items;
    }
}
