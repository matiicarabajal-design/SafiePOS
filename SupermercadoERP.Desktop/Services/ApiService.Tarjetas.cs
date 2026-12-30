using System;
using System.Collections.Generic;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public record TarjetaSubmedioDto(
    long Id,
    short MedioPagoId,
    string MedioPagoNombre,
    string Nombre,
    decimal DescuentoPorcentaje,
    string DiasVigencia,
    bool AplicaHoy,
    bool Activa
)
{
    public string NombreConPromo => AplicaHoy && DescuentoPorcentaje > 0m
        ? $"{Nombre} (-{DescuentoPorcentaje:0.##}%)"
        : Nombre;

    public string PromoResumen => DescuentoPorcentaje > 0m
        ? $"{DescuentoPorcentaje:0.##}% ({DiasVigencia})"
        : "Sin promo";

    public string EstadoTexto => Activa ? "Activa" : "Inactiva";
}

public record GuardarTarjetaRequest(
    short MedioPagoId,
    string Nombre,
    decimal DescuentoPorcentaje,
    string DiasVigencia,
    bool Activa = true
);

public record ResumenTarjetaItemDto(
    short MedioPagoId,
    string MedioPagoNombre,
    long? TarjetaId,
    string TarjetaNombre,
    int CantidadOperaciones,
    decimal MontoTotal
);

public record ResumenTarjetasResponse(
    string Desde,
    string Hasta,
    int TotalOperaciones,
    decimal MontoTotal,
    List<ResumenTarjetaItemDto> Detalle
);

public partial class ApiService
{
    public async Task<List<TarjetaSubmedioDto>> ObtenerTarjetasAsync(bool incluirInactivas = false)
    {
        var url = incluirInactivas ? "/api/v1/tarjetas?incluirInactivas=true" : "/api/v1/tarjetas";
        return await GetListAsync<TarjetaSubmedioDto>(url);
    }

    public async Task<(bool Ok, string Mensaje)> GuardarTarjetaAsync(long? id, GuardarTarjetaRequest req)
    {
        var (ok, error) = id.HasValue
            ? await PutAsync($"/api/v1/tarjetas/{id.Value}", req)
            : await PostAsync("/api/v1/tarjetas", req);

        return ok
            ? (true, id.HasValue ? "Tarjeta actualizada." : "Tarjeta creada.")
            : (false, error ?? "Error al guardar tarjeta.");
    }

    public async Task<bool> DesactivarTarjetaAsync(long id)
    {
        var (ok, _) = await DeleteAsync($"/api/v1/tarjetas/{id}");
        return ok;
    }

    public async Task<ResumenTarjetasResponse?> ObtenerResumenTarjetasAsync(string? desde, string? hasta)
    {
        var url = $"/api/v1/tarjetas/resumen?desde={Uri.EscapeDataString(desde ?? "")}&hasta={Uri.EscapeDataString(hasta ?? "")}";
        return await GetOrDefaultAsync<ResumenTarjetasResponse>(url);
    }
}
