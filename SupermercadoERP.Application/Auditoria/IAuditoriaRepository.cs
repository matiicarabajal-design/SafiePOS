namespace SupermercadoERP.Application.Auditoria;

public record AuditoriaResumenHoyDto(
    long ItemsQuitados,
    long AperturasCajon,
    long AutorizacionesPin,
    long PinsFallidos
);

public record AuditoriaEventoDto(
    long Id,
    string Usuario,
    string Terminal,
    string Accion,
    string Entidad,
    string EntidadId,
    string Detalle,
    string Ip,
    DateTime CreadoEn
);

public interface IAuditoriaRepository
{
    Task<AuditoriaResumenHoyDto> ObtenerResumenHoyAsync();
    Task<List<AuditoriaEventoDto>> ListarAsync(int limite = 100, string? accion = null);
}
