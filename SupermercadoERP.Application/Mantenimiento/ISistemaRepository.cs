namespace SupermercadoERP.Application.Mantenimiento;

public record DiagnosticoDbDto(
    string PostgresVersion,
    long TotalVentas,
    long TotalProductos
);

public record EstadoProduccionDbDto(
    string PostgresVersion,
    string? UltimaMigracion,
    int AdminsConCambioClavePendiente,
    int SupervisoresActivos,
    int SupervisoresSinPin,
    int AdminsConPin,
    long ProductosActivos,
    string FiscalRazonSocial,
    string FiscalCuit,
    string FiscalModo,
    int FiscalPuntoVenta,
    string? FiscalPfxPath,
    string? FiscalPfxPasswordProtegida,
    string? BackupCarpetaExterna,
    string PoliticaFiado,
    decimal TopeSinDni
);

public interface ISistemaRepository
{
    Task<int> PingAsync();
    Task<DiagnosticoDbDto> ObtenerDiagnosticoDbAsync();
    Task<EstadoProduccionDbDto> ObtenerEstadoProduccionDbAsync();
}
