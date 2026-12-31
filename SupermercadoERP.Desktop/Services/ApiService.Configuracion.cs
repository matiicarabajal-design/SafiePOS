using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public record ConfiguracionOperativaDto(
    bool PermitirVentaSinStock,
    bool ArqueoCiegoCajero,
    decimal TopeConsumidorFinalSinDni,
    bool FacturarAutomaticoAlCobrar,
    string? BackupCarpetaExterna = null,
    string PoliticaAnulacionFiadoPagado = "ELEGIBLE"
);

public partial class ApiService
{
    public async Task<ConfiguracionOperativaDto> ObtenerConfiguracionOperativaAsync()
    {
        return await GetOrDefaultAsync<ConfiguracionOperativaDto>("/api/v1/configuracion/operativa")
               ?? new ConfiguracionOperativaDto(true, true, 344488m, false);
    }

    public async Task<(bool Ok, string Mensaje)> GuardarConfiguracionOperativaAsync(ConfiguracionOperativaDto dto)
    {
        var (ok, error) = await PutAsync("/api/v1/configuracion/operativa", dto);
        return ok
            ? (true, "Configuración operativa guardada correctamente.")
            : (false, error ?? "No se pudo guardar la configuración operativa.");
    }
}
