namespace SupermercadoERP.Application.Auth;

public interface IAuthRepository
{
    Task<UsuarioAuthDto?> ObtenerPorUsernameAsync(string username);
    Task<List<UsuarioResumenDto>> ObtenerUsuariosAsync();
    Task<long?> CrearUsuarioAsync(string username, string passwordHash, string rol);
    Task<bool> ActualizarUsuarioAsync(long usuarioId, string rol, bool activo);
    Task<bool> ActualizarPasswordHashAsync(long usuarioId, string nuevoHash);
    Task<(int IntentosFallidos, DateTimeOffset? BloqueadoHasta)> RegistrarIntentoFallidoAsync(long usuarioId, int maxIntentos, TimeSpan duracionBloqueo);
    Task ResetearIntentosFallidosAsync(long usuarioId);
}
