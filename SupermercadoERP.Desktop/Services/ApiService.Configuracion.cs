using System;
using System.Collections.Generic;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using SupermercadoERP.Application.Cajas;

namespace SupermercadoERP.Desktop.Services;

public record ConfiguracionOperativaDto(
    bool PermitirVentaSinStock,
    bool ArqueoCiegoCajero,
    decimal TopeConsumidorFinalSinDni,
    bool FacturarAutomaticoAlCobrar,
    string? BackupCarpetaExterna = null,
    string PoliticaAnulacionFiadoPagado = "ELEGIBLE",
    bool AdminModoCajero = false,
    string? AccesosRapidosPos = null,
    int MonitorActivaSegundos = 30,
    int MonitorParadaMinutos = 3,
    int MonitorOfflineSegundos = 45,
    decimal MonitorTopeEfectivo = 0m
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

    public async Task<SupermercadoERP.Application.Dashboard.ResumenOperativoDto?> ObtenerResumenOperativoAsync(long sucursalId = 1)
    {
        return await GetOrDefaultAsync<SupermercadoERP.Application.Dashboard.ResumenOperativoDto>(
            $"/api/v1/dashboard/resumen-operativo?sucursalId={sucursalId}");
    }

    public async Task<bool> EnviarHeartbeatTerminalAsync(HeartbeatTerminalRequestDto req, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync("/api/v1/cajas/heartbeat", req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<EstadoCajaMonitorDto>> ObtenerMonitorCajasAsync(long sucursalId = 1, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync($"/api/v1/cajas/monitor?sucursalId={sucursalId}", ct);
            if (!resp.IsSuccessStatusCode) return new List<EstadoCajaMonitorDto>();
            return await resp.Content.ReadFromJsonAsync<List<EstadoCajaMonitorDto>>(cancellationToken: ct)
                   ?? new List<EstadoCajaMonitorDto>();
        }
        catch
        {
            return new List<EstadoCajaMonitorDto>();
        }
    }

    public async Task<bool> DesactivarTerminalMonitorAsync(long sucursalId, short numeroCaja)
    {
        var (ok, _) = await DeleteAsync($"/api/v1/cajas/monitor/{sucursalId}/{numeroCaja}");
        return ok;
    }

    public async Task<List<ProductoDto>> ObtenerProductosPreciosModificadosAsync(DateTimeOffset? desde = null, int horas = 24)
    {
        var url = desde.HasValue
            ? $"/api/v1/productos/precios-modificados?desde={Uri.EscapeDataString(desde.Value.ToUniversalTime().ToString("O"))}&limite=1000"
            : $"/api/v1/productos/precios-modificados?horas={Math.Clamp(horas, 1, 2160)}&limite=1000";
        return await GetOrDefaultAsync<List<ProductoDto>>(url) ?? new List<ProductoDto>();
    }
}
