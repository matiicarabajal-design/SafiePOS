namespace SupermercadoERP.Application.Ventas;

public interface IVentaRepository
{
    Task<RegistrarVentaResultadoDto> RegistrarVentaAsync(RegistrarVentaDto dto, Func<bool>? autorizarDescuentoAlto = null);
    Task<RegistrarVentaResultadoDto?> ObtenerPorIdempotencyKeyAsync(Guid idempotencyKey);
    Task<VentaDetalleDto?> ObtenerPorIdAsync(long id);
    Task<List<VentaResumenDto>> ObtenerRecientesAsync(int limite = 50);
    Task<bool> AnularVentaAsync(long id, long usuarioId, string? motivo = null, long? cajaId = null, string? resolucionFiadoPagado = null);
    Task<RegistrarDevolucionResultadoDto> RegistrarDevolucionAsync(RegistrarDevolucionDto dto);
    Task<List<DevolucionResumenDto>> ObtenerDevolucionesPorVentaAsync(long ventaId);
}
