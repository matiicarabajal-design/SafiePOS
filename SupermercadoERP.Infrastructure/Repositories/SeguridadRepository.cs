using Npgsql;
using SupermercadoERP.Application.Seguridad;

namespace SupermercadoERP.Infrastructure.Repositories;

public class SeguridadRepository : ISeguridadRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public SeguridadRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task ActualizarPinSupervisorAsync(long usuarioId, string pinHash)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.usuarios SET pin_supervisor_hash = @h WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("h", pinHash);
        cmd.Parameters.AddWithValue("id", usuarioId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<SupervisorPinCandidateDto>> ObtenerSupervisoresConPinAsync(bool incluirInactivos = false)
    {
        var lista = new List<SupervisorPinCandidateDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id, u.username, u.pin_supervisor_hash
            FROM public.usuarios u
            INNER JOIN public.roles r ON r.id = u.rol_id
            WHERE (@incluirInactivos OR u.activo = TRUE)
              AND UPPER(r.nombre) IN ('ADMIN', 'SUPERVISOR')
              AND u.pin_supervisor_hash IS NOT NULL
            ORDER BY u.id;
            """, conn);
        cmd.Parameters.AddWithValue("incluirInactivos", incluirInactivos);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new SupervisorPinCandidateDto(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }

        return lista;
    }

    public async Task<UsuarioObjetivoPinDto?> ObtenerUsuarioParaPinAsync(long usuarioId)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id, u.username, r.nombre, u.activo
            FROM public.usuarios u
            INNER JOIN public.roles r ON r.id = u.rol_id
            WHERE u.id = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);

        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        return new UsuarioObjetivoPinDto(
            r.GetInt64(0),
            r.GetString(1),
            r.GetString(2),
            r.GetBoolean(3));
    }

    public async Task<bool> DesbloquearUsuarioAsync(long usuarioId)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.usuarios
            SET intentos_fallidos = 0, bloqueado_hasta = NULL
            WHERE id = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
