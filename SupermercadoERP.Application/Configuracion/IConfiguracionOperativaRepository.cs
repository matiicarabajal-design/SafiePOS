namespace SupermercadoERP.Application.Configuracion;

public record ConfiguracionOperativaDto(
    bool PermitirVentaSinStock,
    bool ArqueoCiegoCajero,
    decimal TopeConsumidorFinalSinDni,
    bool FacturarAutomaticoAlCobrar,
    string? BackupCarpetaExterna = null
);

public interface IConfiguracionOperativaRepository
{
    Task<ConfiguracionOperativaDto> ObtenerAsync();
    Task GuardarAsync(ConfiguracionOperativaDto dto);
}
