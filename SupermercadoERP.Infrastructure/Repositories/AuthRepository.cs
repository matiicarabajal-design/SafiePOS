using Npgsql;
using SupermercadoERP.Application.Auth;

namespace SupermercadoERP.Infrastructure.Repositories;

public class AuthRepository : IAuthRepository
{
    private readonly string _connectionString;

    public AuthRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<UsuarioAuthDto?> ObtenerPorUsernameAsync(string username)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           SELECT u.id, u.username, u.password_hash, r.nombre, u.activo,
                                  COALESCE(u.intentos_fallidos, 0), u.bloqueado_hasta,
                                  COALESCE(u.debe_cambiar_password, FALSE)
                           FROM usuarios u
                           INNER JOIN roles r ON r.id = u.rol_id
                           WHERE u.username = @username;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("username", username);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        return new UsuarioAuthDto(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetBoolean(4),
            reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetBoolean(7)
        );
    }

    public async Task<UsuarioAuthDto?> ObtenerPorIdAsync(long usuarioId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           SELECT u.id, u.username, u.password_hash, r.nombre, u.activo,
                                  COALESCE(u.intentos_fallidos, 0), u.bloqueado_hasta,
                                  COALESCE(u.debe_cambiar_password, FALSE)
                           FROM usuarios u
                           INNER JOIN roles r ON r.id = u.rol_id
                           WHERE u.id = @id;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        return new UsuarioAuthDto(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetBoolean(4),
            reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetBoolean(7)
        );
    }

    public async Task<List<UsuarioResumenDto>> ObtenerUsuariosAsync()
    {
        var lista = new List<UsuarioResumenDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           SELECT u.id, u.username, r.nombre, u.activo, (u.pin_supervisor_hash IS NOT NULL)
                           FROM usuarios u
                           INNER JOIN roles r ON r.id = u.rol_id
                           ORDER BY u.id;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lista.Add(new UsuarioResumenDto(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetBoolean(3),
                reader.GetBoolean(4)
            ));
        }

        return lista;
    }

    public async Task<long?> CrearUsuarioAsync(string username, string passwordHash, string rol, bool debeCambiarPassword = true)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlRol = "SELECT id FROM roles WHERE UPPER(nombre) = UPPER(@rol) LIMIT 1;";
        await using var cmdRol = new NpgsqlCommand(sqlRol, conn);
        cmdRol.Parameters.AddWithValue("rol", rol.Trim());
        var rolIdObj = await cmdRol.ExecuteScalarAsync();
        if (rolIdObj is null)
            return null;

        var rolId = Convert.ToInt64(rolIdObj);

        const string sqlInsert = """
                                 INSERT INTO usuarios (username, password_hash, rol_id, activo, debe_cambiar_password)
                                 VALUES (@username, @hash, @rol_id, true, @debe_cambiar)
                                 RETURNING id;
                                 """;

        await using var cmd = new NpgsqlCommand(sqlInsert, conn);
        cmd.Parameters.AddWithValue("username", username.Trim());
        cmd.Parameters.AddWithValue("hash", passwordHash);
        cmd.Parameters.AddWithValue("rol_id", rolId);
        cmd.Parameters.AddWithValue("debe_cambiar", debeCambiarPassword);

        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> ActualizarUsuarioAsync(long usuarioId, string rol, bool activo)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlRol = "SELECT id FROM roles WHERE UPPER(nombre) = UPPER(@rol) LIMIT 1;";
        await using var cmdRol = new NpgsqlCommand(sqlRol, conn);
        cmdRol.Parameters.AddWithValue("rol", rol.Trim());
        var rolIdObj = await cmdRol.ExecuteScalarAsync();
        if (rolIdObj is null)
            return false;

        var rolId = Convert.ToInt64(rolIdObj);
        var rolNorm = rol.Trim().ToUpperInvariant();
        var puedeTenerPin = rolNorm is "ADMIN" or "SUPERVISOR";

        const string sql = """
                           UPDATE usuarios
                           SET rol_id = @rol_id,
                               activo = @activo,
                               pin_supervisor_hash = CASE WHEN @puede_tener_pin THEN pin_supervisor_hash ELSE NULL END
                           WHERE id = @id;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);
        cmd.Parameters.AddWithValue("rol_id", rolId);
        cmd.Parameters.AddWithValue("activo", activo);
        cmd.Parameters.AddWithValue("puede_tener_pin", puedeTenerPin);

        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> ActualizarPasswordHashAsync(long usuarioId, string nuevoHash, bool debeCambiarPassword = false)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           UPDATE usuarios
                           SET password_hash = @hash,
                               debe_cambiar_password = @debe_cambiar
                           WHERE id = @id;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);
        cmd.Parameters.AddWithValue("hash", nuevoHash);
        cmd.Parameters.AddWithValue("debe_cambiar", debeCambiarPassword);

        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<(int IntentosFallidos, DateTimeOffset? BloqueadoHasta)> RegistrarIntentoFallidoAsync(
        long usuarioId, int maxIntentos, TimeSpan duracionBloqueo)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           UPDATE usuarios
                           SET intentos_fallidos = COALESCE(intentos_fallidos, 0) + 1,
                               bloqueado_hasta = CASE
                                   WHEN COALESCE(intentos_fallidos, 0) + 1 >= @max_intentos
                                   THEN now() + @duracion
                                   ELSE bloqueado_hasta
                               END
                           WHERE id = @id
                           RETURNING intentos_fallidos, bloqueado_hasta;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);
        cmd.Parameters.AddWithValue("max_intentos", Math.Max(1, maxIntentos));
        cmd.Parameters.AddWithValue("duracion", duracionBloqueo);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return (0, null);

        return (
            reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1)
        );
    }

    public async Task ResetearIntentosFallidosAsync(long usuarioId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
                           UPDATE usuarios
                           SET intentos_fallidos = 0, bloqueado_hasta = NULL
                           WHERE id = @id;
                           """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", usuarioId);
        await cmd.ExecuteNonQueryAsync();
    }
}
