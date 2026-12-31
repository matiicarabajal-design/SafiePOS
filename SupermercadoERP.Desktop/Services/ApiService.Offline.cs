using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using SupermercadoERP.Application.Offline;

namespace SupermercadoERP.Desktop.Services;

public partial class ApiService
{
    public async Task<SyncCatalogoResponseDto?> ObtenerSyncCatalogoAsync(DateTimeOffset? desdeUtc = null, CancellationToken ct = default)
    {
        try
        {
            var url = desdeUtc.HasValue
                ? $"/api/v1/sync/catalogo?desde={Uri.EscapeDataString(desdeUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}"
                : "/api/v1/sync/catalogo";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<SyncCatalogoResponseDto>(cancellationToken: ct);
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool Conectado, SincronizarVentaOfflineResultadoDto? Data, string? Error)> SincronizarVentaOfflineAsync(
        SincronizarVentaOfflineRequestDto req, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync("/api/v1/ventas/sincronizar-offline", req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                return (true, null, string.IsNullOrWhiteSpace(err) ? resp.ReasonPhrase : err);
            }

            var data = await resp.Content.ReadFromJsonAsync<SincronizarVentaOfflineResultadoDto>(cancellationToken: ct);
            return (true, data, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public async Task<List<ConflictoOfflineDto>> ObtenerConflictosOfflineAsync(string? estado = "PENDIENTE")
    {
        var qs = string.IsNullOrWhiteSpace(estado) ? "" : $"?estado={Uri.EscapeDataString(estado)}";
        return await GetOrDefaultAsync<List<ConflictoOfflineDto>>($"/api/v1/ventas/conflictos-offline{qs}")
               ?? new List<ConflictoOfflineDto>();
    }

    public async Task<(bool Ok, string? Error)> ResolverConflictoOfflineAsync(long conflictoId, string accion, string? observacion)
    {
        return await PostAsync($"/api/v1/ventas/conflictos-offline/{conflictoId}/resolver",
            new ResolverConflictoOfflineRequestDto(accion, observacion));
    }
}
