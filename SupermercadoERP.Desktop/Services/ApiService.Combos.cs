using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public record PromocionComboItemDesktopDto(
    long ProductoId,
    string? ProductoDescripcion,
    int CantidadRequerida
);

public record PromocionComboDesktopDto(
    long Id,
    string Nombre,
    string Tipo,
    int CantidadRequerida,
    int CantidadPaga,
    decimal? PrecioCombo,
    decimal? PorcentajeDescuento,
    long? CategoriaId,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    bool Activo,
    List<PromocionComboItemDesktopDto> Items
)
{
    public string ReglaTexto => Tipo switch
    {
        "COMBO_FIJO" => $"Combo fijo ${PrecioCombo:N2} ({Items.Count} ítems)",
        "MIX_N_X_M" => $"Mix {CantidadRequerida}x{CantidadPaga}" + (Items.Count > 0 ? $" ({Items.Count} prod.)" : " (categoría)"),
        "SEGUNDA_UNIDAD" => $"2da unid. {PorcentajeDescuento:0.##}% OFF" + (Items.Count > 0 ? $" ({Items.Count} prod.)" : " (categoría)"),
        _ => Tipo
    };

    public string DetalleItemsTexto => Items.Count > 0
        ? string.Join(" + ", Items.Select(i => i.CantidadRequerida > 1 ? $"{i.CantidadRequerida}x {i.ProductoDescripcion}" : (i.ProductoDescripcion ?? $"#{i.ProductoId}")))
        : (CategoriaId.HasValue ? $"Categoría #{CategoriaId}" : "General");
}

public record CrearPromocionComboItemRequest(long ProductoId, int CantidadRequerida = 1);

public record CrearPromocionComboRequest(
    string Nombre,
    string Tipo,
    int CantidadRequerida,
    int CantidadPaga,
    decimal? PrecioCombo,
    decimal? PorcentajeDescuento,
    long? CategoriaId,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    List<CrearPromocionComboItemRequest> Items
);

public partial class ApiService
{
    public async Task<List<PromocionComboDesktopDto>> ObtenerCombosAsync()
    {
        return await GetOrDefaultAsync<List<PromocionComboDesktopDto>>("/api/v1/promociones/combos")
               ?? new List<PromocionComboDesktopDto>();
    }

    public async Task<(bool Ok, string? Error)> CrearComboAsync(CrearPromocionComboRequest req)
    {
        return await PostAsync("/api/v1/promociones/combos", req);
    }

    public async Task<(bool Ok, string? Error)> DesactivarComboAsync(long id)
    {
        return await DeleteAsync($"/api/v1/promociones/combos/{id}");
    }
}
