namespace SupermercadoERP.Application.Proveedores;

public record MovimientoProveedorDto(
    long Id,
    long ProveedorId,
    long? CompraId,
    string UsuarioNombre,
    string MedioPago,
    string Tipo,
    decimal Monto,
    decimal SaldoAnterior,
    decimal SaldoPosterior,
    string? Comprobante,
    string? Observaciones,
    DateTimeOffset CreadoEn
);

public record CuentaProveedorResumenDto(
    long ProveedorId,
    string RazonSocial,
    decimal SaldoActual,
    List<MovimientoProveedorDto> Movimientos
);

public record RegistrarPagoProveedorDto(
    decimal Monto,
    string MedioPago,
    string? Comprobante,
    string? Observaciones,
    long? CompraId = null
);

public record CompraVencimientoDto(
    long CompraId,
    long ProveedorId,
    string ProveedorNombre,
    string? NumeroComprobante,
    decimal Total,
    decimal MontoPagado,
    decimal Pendiente,
    DateOnly? FechaVencimiento,
    bool Vencida
);

public interface IProveedorCuentaRepository
{
    Task<CuentaProveedorResumenDto?> ObtenerCuentaAsync(long proveedorId, int limite = 50);
    Task<decimal> RegistrarPagoAsync(long proveedorId, long usuarioId, RegistrarPagoProveedorDto dto);
    Task<List<CompraVencimientoDto>> ObtenerVencimientosPendientesAsync();
}
