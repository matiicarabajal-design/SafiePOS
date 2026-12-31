using SupermercadoERP.Application.Common;
using SupermercadoERP.Application.Offline;

namespace SupermercadoERP.Application.Ventas;

public interface IVentaRepository
{
    Task<RegistrarVentaResultadoDto> RegistrarVentaAsync(RegistrarVentaDto dto, Func<bool>? autorizarDescuentoAlto = null);
    Task<RegistrarVentaResultadoDto?> ObtenerPorIdempotencyKeyAsync(Guid idempotencyKey);
    Task<VentaDetalleDto?> ObtenerPorIdAsync(long id);
    Task<List<VentaResumenDto>> ObtenerRecientesAsync(int limite = 50);
    Task<ResultadoPaginadoDto<VentaResumenDto>> BuscarAsync(BuscarVentasFiltroDto filtro);
    Task<bool> AnularVentaAsync(long id, long usuarioId, string? motivo = null, long? cajaId = null, string? resolucionFiadoPagado = null, bool confirmarImpactoCajaAjena = false);
    Task<RegistrarDevolucionResultadoDto> RegistrarDevolucionAsync(RegistrarDevolucionDto dto);
    Task<List<DevolucionResumenDto>> ObtenerDevolucionesPorVentaAsync(long ventaId);
    Task<List<ContracargoPendienteDto>> ObtenerContracargosAsync(string? estado = null, long? ventaId = null);
    Task<bool> ResolverContracargoAsync(long contracargoId, long usuarioId, string referenciaReversa, string? observaciones = null);
    Task<SincronizarVentaOfflineResultadoDto> SincronizarVentaOfflineAsync(SincronizarVentaOfflineRequestDto req);
    Task<List<ConflictoOfflineDto>> ListarConflictosOfflineAsync(string? estado = null);
    Task<bool> ResolverConflictoOfflineAsync(long conflictoId, long usuarioId, string accion, string? observacion = null);
}
