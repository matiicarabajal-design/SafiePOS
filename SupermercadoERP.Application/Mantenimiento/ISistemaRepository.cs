namespace SupermercadoERP.Application.Mantenimiento;

public record DiagnosticoDbDto(
    string PostgresVersion,
    long TotalVentas,
    long TotalProductos
);

public interface ISistemaRepository
{
    Task<int> PingAsync();
    Task<DiagnosticoDbDto> ObtenerDiagnosticoDbAsync();
}
