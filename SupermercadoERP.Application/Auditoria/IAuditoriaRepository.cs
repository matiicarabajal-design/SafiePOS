namespace SupermercadoERP.Application.Auditoria;

public record AuditoriaResumenHoyDto(
    long ItemsQuitados,
    long AperturasCajon,
    long AutorizacionesPin,
    long PinsFallidos,
    long Anulaciones = 0,
    long Devoluciones = 0,
    long DiferenciasArqueo = 0,
    long EgresosCaja = 0,
    long DescuentosAltos = 0,
    long BajasPrecio = 0,
    long AjustesStockNegativo = 0,
    long AjustesCreditoCliente = 0,
    long CarritosVaciados = 0,
    long LoginsFallidos = 0,
    long VentasStockNegativo = 0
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
    Task<List<AuditoriaEventoDto>> ListarAsync(int limite = 100, string? accion = null, string? buscar = null);
}
