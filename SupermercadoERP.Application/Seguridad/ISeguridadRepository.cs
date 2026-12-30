namespace SupermercadoERP.Application.Seguridad;

public record SupervisorPinCandidateDto(long Id, string Username, string PinHash);

public interface ISeguridadRepository
{
    Task ActualizarPinSupervisorAsync(long usuarioId, string pinHash);
    Task<List<SupervisorPinCandidateDto>> ObtenerSupervisoresConPinAsync();
    Task<bool> DesbloquearUsuarioAsync(long usuarioId);
}
