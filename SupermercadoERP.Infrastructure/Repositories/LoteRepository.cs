using Npgsql;
using SupermercadoERP.Application.Lotes;

namespace SupermercadoERP.Infrastructure.Repositories;

public class LoteRepository : ILoteRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public LoteRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<long> CrearAsync(CrearLoteDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.lotes_productos (producto_id, numero_lote, fecha_vencimiento, cantidad_actual, observaciones)
            VALUES (@pid, @lote, @vto, @cant, @obs) RETURNING id;
            """, conn);
        cmd.Parameters.AddWithValue("pid", dto.ProductoId);
        cmd.Parameters.AddWithValue("lote", dto.NumeroLote.Trim());
        cmd.Parameters.AddWithValue("vto", dto.FechaVencimiento.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("cant", dto.CantidadActual);
        cmd.Parameters.AddWithValue("obs", (object?)dto.Observaciones ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<int> ObtenerDiasAlertaAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT dias_alerta_vencimiento FROM public.configuracion_alertas WHERE id = 1;", conn);
        var val = await cmd.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? 30 : Math.Clamp(Convert.ToInt32(val), 1, 365);
    }

    public async Task GuardarDiasAlertaAsync(int diasAlerta)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.configuracion_alertas (id, dias_alerta_vencimiento, actualizado_en)
            VALUES (1, @d, NOW())
            ON CONFLICT (id) DO UPDATE SET dias_alerta_vencimiento = EXCLUDED.dias_alerta_vencimiento, actualizado_en = NOW();
            """, conn);
        cmd.Parameters.AddWithValue("d", Math.Clamp(diasAlerta, 1, 365));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<LotePorVencerDto>> ListarPorVencerAsync(int? dias = null)
    {
        var diasEfectivos = dias.HasValue
            ? Math.Clamp(dias.Value, 1, 365)
            : await ObtenerDiasAlertaAsync();

        var lista = new List<LotePorVencerDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT l.id, l.producto_id, p.descripcion, l.numero_lote, l.fecha_vencimiento,
                   l.cantidad_actual, (l.fecha_vencimiento - CURRENT_DATE) AS dias_restantes
            FROM public.lotes_productos l
            JOIN public.productos p ON p.id = l.producto_id
            WHERE l.activo = TRUE
              AND l.cantidad_actual > 0
              AND l.fecha_vencimiento <= CURRENT_DATE + (@dias * INTERVAL '1 day')
            ORDER BY l.fecha_vencimiento ASC;
            """, conn);
        cmd.Parameters.AddWithValue("dias", diasEfectivos);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var diasRest = r.GetInt32(6);
            lista.Add(new LotePorVencerDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetString(3),
                DateOnly.FromDateTime(r.GetDateTime(4)),
                r.GetDecimal(5),
                diasRest,
                diasRest < 0
            ));
        }

        return lista;
    }

    public async Task<bool> DesactivarAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.lotes_productos SET activo = FALSE WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
