namespace SupermercadoERP.Application.Fiscal;

public record ConfigFiscalRecordDto(
    string RazonSocial,
    string Cuit,
    string CondicionIva,
    int PuntoVenta,
    string? IngresosBrutos,
    DateOnly? InicioActividades,
    string? DomicilioComercial,
    string ModoAfip,
    string? CertificadoPfxPath,
    bool TienePasswordCertificado
);

public record ActualizarConfigFiscalDto(
    string RazonSocial,
    string Cuit,
    string CondicionIva,
    int PuntoVenta,
    string? IngresosBrutos,
    DateOnly? InicioActividades,
    string? DomicilioComercial,
    string ModoAfip,
    string? CertificadoPfxPath,
    string? CertificadoPasswordProtegida
);

public record ComprobanteFiscalResumenDto(
    long Id,
    long? VentaId,
    short TipoComprobanteAfip,
    string Letra,
    int PuntoVenta,
    long NumeroComprobante,
    string Cae,
    DateOnly? CaeVencimiento,
    DateOnly FechaEmision,
    decimal ImporteTotal,
    string Modo,
    string Resultado,
    string QrUrl
);

public interface IFiscalRepository
{
    Task<ConfigFiscalRecordDto?> ObtenerConfigAsync();
    Task ActualizarConfigAsync(ActualizarConfigFiscalDto dto);
    Task<List<ComprobanteFiscalResumenDto>> ListarComprobantesAsync(int limite = 50);
}
