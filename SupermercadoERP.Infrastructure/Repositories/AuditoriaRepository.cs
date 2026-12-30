using Npgsql;
using SupermercadoERP.Application.Auditoria;

namespace SupermercadoERP.Infrastructure.Repositories;

public class AuditoriaRepository : IAuditoriaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public AuditoriaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<AuditoriaResumenHoyDto> ObtenerResumenHoyAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT
                COUNT(*) FILTER (WHERE accion = 'QUITAR_ITEM_CARRITO') AS items_quitados,
                COUNT(*) FILTER (WHERE accion = 'ABRIR_CAJON_MANUAL') AS aperturas_cajon,
                COUNT(*) FILTER (WHERE accion = 'AUTORIZACION_SUPERVISOR') AS autorizaciones_pin,
                COUNT(*) FILTER (WHERE accion = 'PIN_SUPERVISOR_FALLIDO') AS pins_fallidos
            FROM public.auditoria_eventos
            WHERE creado_en::date = CURRENT_DATE;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
        {
            return new AuditoriaResumenHoyDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetInt64(3)
            );
        }

        return new AuditoriaResumenHoyDto(0, 0, 0, 0);
    }

    public async Task<List<AuditoriaEventoDto>> ListarAsync(int limite = 100, string? accion = null)
    {
        var lista = new List<AuditoriaEventoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT id, usuario_nombre, terminal_nombre, accion, entidad, entidad_id, detalle, ip_origen, creado_en
            FROM public.auditoria_eventos
            WHERE (@acc IS NULL OR accion = @acc)
            ORDER BY id DESC
            LIMIT @lim;
            """, conn);

        cmd.Parameters.AddWithValue("acc", string.IsNullOrWhiteSpace(accion) ? DBNull.Value : accion.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 500));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new AuditoriaEventoDto(
                r.GetInt64(0),
                r.GetString(1),
                r.IsDBNull(2) ? "" : r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.IsDBNull(5) ? "" : r.GetString(5),
                r.IsDBNull(6) ? "" : r.GetString(6),
                r.IsDBNull(7) ? "" : r.GetString(7),
                r.GetDateTime(8)
            ));
        }

        return lista;
    }
}
