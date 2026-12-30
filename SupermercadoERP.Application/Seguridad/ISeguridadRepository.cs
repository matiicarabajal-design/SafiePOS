namespace SupermercadoERP.Application.Seguridad;

public record SupervisorPinCandidateDto(long Id, string Username, string PinHash);

public record UsuarioObjetivoPinDto(long Id, string Username, string Rol, bool Activo);

public interface ISeguridadRepository
{
    Task ActualizarPinSupervisorAsync(long usuarioId, string pinHash);
    Task<List<SupervisorPinCandidateDto>> ObtenerSupervisoresConPinAsync();
    Task<UsuarioObjetivoPinDto?> ObtenerUsuarioParaPinAsync(long usuarioId);
    Task<bool> DesbloquearUsuarioAsync(long usuarioId);
}
