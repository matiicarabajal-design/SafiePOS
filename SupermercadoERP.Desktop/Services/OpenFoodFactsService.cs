using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public record OpenFoodFactsProducto(
    string CodigoBarras,
    string Descripcion,
    string? Marca,
    string? Cantidad
);

public static class OpenFoodFactsService
{
    private static readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    static OpenFoodFactsService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SupermercadoERP/1.0 (Argentina POS)");
    }

    public static async Task<OpenFoodFactsProducto?> BuscarPorCodigoAsync(string codigoBarras)
    {
        var limpio = (codigoBarras ?? string.Empty).Trim();
        if (limpio.Length < 6) return null;

        try
        {
            var url = $"https://world.openfoodfacts.org/api/v2/product/{Uri.EscapeDataString(limpio)}.json?fields=product_name,product_name_es,brands,quantity";
            using var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);

            if (!doc.RootElement.TryGetProperty("status", out var statusEl) || statusEl.GetInt32() != 1)
                return null;

            if (!doc.RootElement.TryGetProperty("product", out var prodEl))
                return null;

            string? nombre = null;
            if (prodEl.TryGetProperty("product_name_es", out var nEs) && !string.IsNullOrWhiteSpace(nEs.GetString()))
                nombre = nEs.GetString()?.Trim();
            else if (prodEl.TryGetProperty("product_name", out var nGen) && !string.IsNullOrWhiteSpace(nGen.GetString()))
                nombre = nGen.GetString()?.Trim();

            var marca = prodEl.TryGetProperty("brands", out var mEl) ? mEl.GetString()?.Trim() : null;
            var cant = prodEl.TryGetProperty("quantity", out var qEl) ? qEl.GetString()?.Trim() : null;

            if (string.IsNullOrWhiteSpace(nombre)) return null;

            var descCompleta = !string.IsNullOrWhiteSpace(cant) && !nombre.Contains(cant, StringComparison.OrdinalIgnoreCase)
                ? $"{nombre} {cant}"
                : nombre;

            return new OpenFoodFactsProducto(limpio, descCompleta, marca, cant);
        }
        catch
        {
            return null;
        }
    }
}
