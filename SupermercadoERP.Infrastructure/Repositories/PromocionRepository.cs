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
}
