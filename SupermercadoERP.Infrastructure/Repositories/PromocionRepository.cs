using Npgsql;
using SupermercadoERP.Application.Promociones;

namespace SupermercadoERP.Infrastructure.Repositories;

public class PromocionRepository : IPromocionRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public PromocionRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<List<ListaPrecioDto>> ListarListasPreciosAsync()
    {
        var res = new List<ListaPrecioDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT id, nombre, ajuste_porcentaje, es_default, activa FROM public.listas_precios WHERE activa = TRUE ORDER BY es_default DESC, nombre;", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            res.Add(new ListaPrecioDto(r.GetInt64(0), r.GetString(1), r.GetDecimal(2), r.GetBoolean(3), r.GetBoolean(4)));
        return res;
    }

    public async Task<long> CrearListaPrecioAsync(CrearListaPrecioDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.listas_precios (nombre, ajuste_porcentaje, es_default)
            VALUES (@n, @a, @d) RETURNING id;
            """, conn);
        cmd.Parameters.AddWithValue("n", dto.Nombre.Trim());
        cmd.Parameters.AddWithValue("a", dto.AjustePorcentaje);
        cmd.Parameters.AddWithValue("d", dto.EsDefault);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> DesactivarListaPrecioAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.listas_precios SET activa = FALSE WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<List<PromocionDto>> ListarPromocionesAsync()
    {
        var res = new List<PromocionDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT id, nombre, tipo, producto_id, categoria_id, cantidad_minima,
                   lleva_n, paga_m, descuento_porcentaje, vigente_desde, vigente_hasta, activa
            FROM public.promociones
            WHERE activa = TRUE
            ORDER BY id DESC;
            """, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            res.Add(new PromocionDto(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetInt64(4),
                r.GetDecimal(5),
                r.IsDBNull(6) ? null : r.GetInt32(6),
                r.IsDBNull(7) ? null : r.GetInt32(7),
                r.GetDecimal(8),
                r.IsDBNull(9) ? null : DateOnly.FromDateTime(r.GetDateTime(9)),
                r.IsDBNull(10) ? null : DateOnly.FromDateTime(r.GetDateTime(10)),
                r.GetBoolean(11)
            ));
        }
        return res;
    }

    public async Task<long> CrearPromocionAsync(CrearPromocionDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.promociones (nombre, tipo, producto_id, categoria_id, cantidad_minima, lleva_n, paga_m, descuento_porcentaje, vigente_desde, vigente_hasta)
            VALUES (@n, @t, @pid, @cid, @cmin, @ln, @pm, @dp, @vd, @vh) RETURNING id;
            """, conn);
        cmd.Parameters.AddWithValue("n", dto.Nombre.Trim());
        cmd.Parameters.AddWithValue("t", dto.Tipo);
        cmd.Parameters.AddWithValue("pid", (object?)dto.ProductoId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("cid", (object?)dto.CategoriaId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("cmin", dto.CantidadMinima);
        cmd.Parameters.AddWithValue("ln", (object?)dto.LlevaN ?? DBNull.Value);
        cmd.Parameters.AddWithValue("pm", (object?)dto.PagaM ?? DBNull.Value);
        cmd.Parameters.AddWithValue("dp", dto.DescuentoPorcentaje);
        cmd.Parameters.AddWithValue("vd", dto.VigenteDesde.HasValue ? dto.VigenteDesde.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
        cmd.Parameters.AddWithValue("vh", dto.VigenteHasta.HasValue ? dto.VigenteHasta.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> DesactivarPromocionAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.promociones SET activa = FALSE WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<List<PromocionComboDto>> ListarCombosAsync()
    {
        var combos = new List<PromocionComboDto>();
        var itemsPorCombo = new Dictionary<long, List<PromocionComboItemDto>>();

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using (var cmdItems = new NpgsqlCommand("""
            SELECT i.combo_id, i.producto_id, p.descripcion, i.cantidad_requerida
            FROM public.promocion_combo_items i
            JOIN public.productos p ON p.id = i.producto_id
            ORDER BY i.id;
            """, conn))
        {
            await using var ri = await cmdItems.ExecuteReaderAsync();
            while (await ri.ReadAsync())
            {
                var cid = ri.GetInt64(0);
                if (!itemsPorCombo.TryGetValue(cid, out var list))
                {
                    list = new List<PromocionComboItemDto>();
                    itemsPorCombo[cid] = list;
                }
                list.Add(new PromocionComboItemDto(ri.GetInt64(1), ri.GetString(2), ri.GetInt32(3)));
            }
        }

        await using var cmd = new NpgsqlCommand("""
            SELECT id, nombre, tipo, cantidad_requerida, cantidad_paga,
                   precio_combo, porcentaje_descuento, categoria_id,
                   vigente_desde, vigente_hasta, activo
            FROM public.promocion_combos
            WHERE activo = TRUE
            ORDER BY id DESC;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var id = r.GetInt64(0);
            combos.Add(new PromocionComboDto(
                id,
                r.GetString(1),
                r.GetString(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.IsDBNull(5) ? null : r.GetDecimal(5),
                r.IsDBNull(6) ? null : r.GetDecimal(6),
                r.IsDBNull(7) ? null : r.GetInt64(7),
                r.IsDBNull(8) ? null : DateOnly.FromDateTime(r.GetDateTime(8)),
                r.IsDBNull(9) ? null : DateOnly.FromDateTime(r.GetDateTime(9)),
                r.GetBoolean(10),
                itemsPorCombo.GetValueOrDefault(id) ?? new List<PromocionComboItemDto>()
            ));
        }

        return combos;
    }

    public async Task<long> CrearComboAsync(CrearPromocionComboDto dto)
    {
        var tipo = (dto.Tipo ?? string.Empty).Trim().ToUpperInvariant();
        if (!PromocionComboMotor.EsTipoValido(tipo))
            throw new InvalidOperationException("Tipo de combo inválido. Valores permitidos: MIX_N_X_M, COMBO_FIJO, SEGUNDA_UNIDAD.");

        if (tipo == "COMBO_FIJO")
        {
            if (!dto.PrecioCombo.HasValue || dto.PrecioCombo.Value <= 0m)
                throw new InvalidOperationException("El combo precio fijo requiere un precio mayor a 0.");
            if (dto.Items is null || dto.Items.Count < 2)
                throw new InvalidOperationException("Un combo precio fijo requiere al menos 2 productos.");
        }
        else if (tipo == "MIX_N_X_M")
        {
            if (dto.CantidadRequerida < 2 || dto.CantidadPaga < 1 || dto.CantidadPaga >= dto.CantidadRequerida)
                throw new InvalidOperationException("Mix & Match NxM requiere Lleva >= 2 y Paga entre 1 y Lleva - 1.");
            if (!dto.CategoriaId.HasValue && (dto.Items is null || dto.Items.Count == 0))
                throw new InvalidOperationException("Indicá una categoría o al menos un producto para el Mix & Match.");
        }
        else if (tipo == "SEGUNDA_UNIDAD")
        {
            if (!dto.PorcentajeDescuento.HasValue || dto.PorcentajeDescuento.Value <= 0m || dto.PorcentajeDescuento.Value > 100m)
                throw new InvalidOperationException("La promoción de 2da unidad requiere un porcentaje entre 1 y 100.");
            if (!dto.CategoriaId.HasValue && (dto.Items is null || dto.Items.Count == 0))
                throw new InvalidOperationException("Indicá una categoría o al menos un producto para la 2da unidad.");
        }

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long id;
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO public.promocion_combos
                (nombre, tipo, cantidad_requerida, cantidad_paga, precio_combo,
                 porcentaje_descuento, categoria_id, vigente_desde, vigente_hasta)
            VALUES (@n, @t, @cr, @cp, @pc, @pd, @cid, @vd, @vh)
            RETURNING id;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("n", dto.Nombre.Trim());
            cmd.Parameters.AddWithValue("t", tipo);
            cmd.Parameters.AddWithValue("cr", Math.Max(1, dto.CantidadRequerida));
            cmd.Parameters.AddWithValue("cp", Math.Max(1, dto.CantidadPaga));
            cmd.Parameters.AddWithValue("pc", (object?)dto.PrecioCombo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pd", (object?)dto.PorcentajeDescuento ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cid", (object?)dto.CategoriaId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("vd", dto.VigenteDesde.HasValue ? dto.VigenteDesde.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
            cmd.Parameters.AddWithValue("vh", dto.VigenteHasta.HasValue ? dto.VigenteHasta.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value);
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        if (dto.Items is not null)
        {
            foreach (var it in dto.Items.GroupBy(x => x.ProductoId).Select(g => new { ProductoId = g.Key, Cant = g.Sum(x => Math.Max(1, x.CantidadRequerida)) }))
            {
                await using var cmdIt = new NpgsqlCommand("""
                    INSERT INTO public.promocion_combo_items (combo_id, producto_id, cantidad_requerida)
                    VALUES (@cid, @pid, @cant)
                    ON CONFLICT (combo_id, producto_id) DO UPDATE SET cantidad_requerida = EXCLUDED.cantidad_requerida;
                    """, conn, tx);
                cmdIt.Parameters.AddWithValue("cid", id);
                cmdIt.Parameters.AddWithValue("pid", it.ProductoId);
                cmdIt.Parameters.AddWithValue("cant", it.Cant);
                await cmdIt.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();
        return id;
    }

    public async Task<bool> DesactivarComboAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.promocion_combos SET activo = FALSE WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
