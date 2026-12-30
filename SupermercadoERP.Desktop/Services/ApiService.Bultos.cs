using System;
using System.Collections.Generic;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public record BultoDto(
    long Id,
    long ProductoId,
    string ProductoDescripcion,
    string? ProductoCodigoBarras,
    string CodigoBulto,
    string NombreBulto,
    decimal UnidadesPorBulto,
    decimal PrecioUnitario,
    bool Activo
)
{
    public decimal PrecioBultoCalculado => Math.Round(PrecioUnitario * UnidadesPorBulto, 2);
    public string DetalleTexto => $"{UnidadesPorBulto:0.###} u. × ${PrecioUnitario:N2} = ${PrecioBultoCalculado:N2}";
}

public record CrearBultoRequest(
    long ProductoId,
    string CodigoBulto,
    string NombreBulto,
    decimal UnidadesPorBulto
);

public partial class ApiService
{
    public async Task<List<BultoDto>> ObtenerBultosAsync()
    {
        return await GetListAsync<BultoDto>("/api/v1/bultos");
    }

    public async Task<BultoDto?> BuscarBultoPorCodigoAsync(string codigo)
    {
        if (string.IsNullOrWhiteSpace(codigo)) return null;
        return await GetOrDefaultAsync<BultoDto>($"/api/v1/bultos/buscar/{Uri.EscapeDataString(codigo.Trim())}");
    }

    public async Task<(bool Ok, string Mensaje)> CrearBultoAsync(CrearBultoRequest req)
    {
        var (ok, error) = await PostAsync("/api/v1/bultos", req);
        return ok ? (true, "Bulto/pack guardado.") : (false, error ?? "Error al guardar bulto.");
    }

    public async Task<bool> EliminarBultoAsync(long id)
    {
        var (ok, _) = await DeleteAsync($"/api/v1/bultos/{id}");
        return ok;
    }

    public async Task<List<StockBajoDto>> ObtenerStockBajoSugerenciasAsync(long sucursalId = 1)
    {
        return await GetListAsync<StockBajoDto>($"/api/v1/reportes/stock-bajo?sucursalId={sucursalId}&incluirSinMinimo=false");
    }
}
