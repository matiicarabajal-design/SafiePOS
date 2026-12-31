using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

// --- Inventario Físico ---
public record InventarioFisicoItemDto(
    long Id, long ProductoId, string CodigoBarras, string Descripcion,
    decimal StockTeorico, decimal StockContado, decimal CostoUnitario,
    decimal Diferencia, decimal DiferenciaValor)
{
    public string DiferenciaTexto => Diferencia >= 0 ? $"+{Diferencia:0.###}" : $"{Diferencia:0.###}";
    public string DiferenciaValorTexto => DiferenciaValor >= 0 ? $"+${DiferenciaValor:N2}" : $"-${Math.Abs(DiferenciaValor):N2}";
}

public record InventarioFisicoDto(
    long Id, long SucursalId, long UsuarioId, string UsuarioNombre, string Estado,
    string? Observaciones, decimal TotalDiferenciaValor, DateTimeOffset CreadoEn,
    DateTimeOffset? AplicadoEn, List<InventarioFisicoItemDto> Items);

public record AplicarInventarioResultadoDto(long InventarioId, int ItemsAjustados, decimal DiferenciaValorTotal, string Mensaje);

// --- Cuenta Corriente Proveedores ---
public record MovimientoProveedorDto(
    long Id, long ProveedorId, long? CompraId, string UsuarioNombre, string MedioPago,
    string Tipo, decimal Monto, decimal SaldoAnterior, decimal SaldoPosterior,
    string? Comprobante, string? Observaciones, DateTimeOffset CreadoEn)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM HH:mm");
}

public record CuentaProveedorResumenDto(long ProveedorId, string RazonSocial, decimal SaldoActual, List<MovimientoProveedorDto> Movimientos);

public record CompraVencimientoDto(
    long CompraId, long ProveedorId, string ProveedorNombre, string? NumeroComprobante,
    decimal Total, decimal MontoPagado, decimal Pendiente, string? FechaVencimiento, bool Vencida)
{
    public string EstadoTexto => Vencida ? "VENCIDA" : "PENDIENTE";
}

// --- Códigos Alternativos EAN ---
public record CodigoAlternativoDto(long Id, long ProductoId, string CodigoBarras, string? DescripcionPresentacion);

// --- Gastos Operativos y Resultado Neto ---
public record GastoOperativoDto(
    long Id, string Fecha, string Categoria, string Descripcion, decimal Monto,
    string MedioPago, string UsuarioNombre, DateTimeOffset CreadoEn);

public record GastoPorCategoriaDto(string Categoria, decimal Total);

public record ResultadoNetoDto(
    string Desde, string Hasta, decimal VentasTotales, decimal CostoMercaderia,
    decimal GananciaBruta, decimal GastosOperativos, decimal ResultadoNeto,
    decimal MargenNetoPorcentaje, List<GastoPorCategoriaDto> GastosPorCategoria);

// --- Mercado Pago QR ---
public record ConfigMercadoPagoDto(bool Habilitado, bool TieneAccessToken, string? UserId, string? ExternalPosId, string? ExternalStoreId);
public record OrdenQrMercadoPagoDto(string ExternalReference, decimal Monto, string Estado, string Modo, string Mensaje);

public partial class ApiService
{
    // --- Inventario Físico ---
    public Task<InventarioFisicoDto?> ObtenerInventarioAbiertoAsync(long sucursalId = 1)
        => GetOrDefaultAsync<InventarioFisicoDto>($"/api/v1/inventario/abierto?sucursalId={sucursalId}");

    public async Task<(bool Ok, InventarioFisicoDto? Data, string? Error)> AbrirInventarioAsync(long sucursalId, string? obs)
        => await PostAsync<object, InventarioFisicoDto>("/api/v1/inventario/abrir", new { sucursalId, observaciones = obs });

    public async Task<(bool Ok, InventarioFisicoDto? Data, string? Error)> RegistrarConteoInventarioAsync(
        long inventarioId, long? productoId, string? codigoBarras, decimal cantidadContada, bool sumar)
        => await PostAsync<object, InventarioFisicoDto>($"/api/v1/inventario/{inventarioId}/contar",
            new { productoId, codigoBarras, cantidadContada, sumar });

    public async Task<(bool Ok, AplicarInventarioResultadoDto? Data, string? Error)> AplicarInventarioAsync(long inventarioId)
        => await PostAsync<object, AplicarInventarioResultadoDto>($"/api/v1/inventario/{inventarioId}/aplicar", new { });

    public Task<(bool Ok, string? Error)> CancelarInventarioAsync(long inventarioId)
        => DeleteAsync($"/api/v1/inventario/{inventarioId}");

    // --- Cuenta Corriente Proveedores ---
    public Task<CuentaProveedorResumenDto?> ObtenerCuentaProveedorAsync(long proveedorId)
        => GetOrDefaultAsync<CuentaProveedorResumenDto>($"/api/v1/proveedores/{proveedorId}/cuenta");

    public async Task<(bool Ok, string Mensaje)> RegistrarPagoProveedorAsync(
        long proveedorId, decimal monto, string medioPago, string? comprobante, string? observaciones, long? compraId = null)
    {
        var (ok, err) = await PostAsync($"/api/v1/proveedores/{proveedorId}/pagos",
            new { monto, medioPago, comprobante, observaciones, compraId });
        return ok ? (true, "Pago a proveedor registrado correctamente.") : (false, err ?? "No se pudo registrar el pago.");
    }

    public Task<List<CompraVencimientoDto>> ObtenerVencimientosProveedoresAsync()
        => GetListAsync<CompraVencimientoDto>("/api/v1/proveedores/vencimientos");

    // --- Códigos Alternativos ---
    public Task<List<CodigoAlternativoDto>> ListarCodigosAlternativosAsync(long productoId)
        => GetListAsync<CodigoAlternativoDto>($"/api/v1/productos/{productoId}/codigos-alternativos");

    public async Task<(bool Ok, string Mensaje)> AgregarCodigoAlternativoAsync(long productoId, string codigoBarras, string? descripcionPresentacion)
    {
        var (ok, err) = await PostAsync($"/api/v1/productos/{productoId}/codigos-alternativos",
            new { codigoBarras, descripcionPresentacion });
        return ok ? (true, "Código alternativo agregado.") : (false, err ?? "No se pudo agregar el código.");
    }

    public Task<(bool Ok, string? Error)> EliminarCodigoAlternativoAsync(long codigoId)
        => DeleteAsync($"/api/v1/productos/codigos-alternativos/{codigoId}");

    public Task<ProductoDto?> BuscarProductoPorCodigoEnApiAsync(string codigoBarras)
        => GetOrDefaultAsync<ProductoDto>($"/api/v1/productos/codigo/{Uri.EscapeDataString(codigoBarras.Trim())}");

    // --- Gastos Operativos y Resultado Neto ---
    public Task<List<GastoOperativoDto>> ListarGastosAsync(string? desde, string? hasta)
        => GetListAsync<GastoOperativoDto>($"/api/v1/gastos?desde={Uri.EscapeDataString(desde ?? "")}&hasta={Uri.EscapeDataString(hasta ?? "")}");

    public async Task<(bool Ok, string Mensaje)> CrearGastoAsync(string fecha, string categoria, string descripcion, decimal monto, string medioPago)
    {
        var (ok, err) = await PostAsync("/api/v1/gastos", new { fecha, categoria, descripcion, monto, medioPago });
        return ok ? (true, "Gasto operativo registrado.") : (false, err ?? "Error al registrar gasto.");
    }

    public Task<(bool Ok, string? Error)> EliminarGastoAsync(long id)
        => DeleteAsync($"/api/v1/gastos/{id}");

    public Task<ResultadoNetoDto?> ObtenerResultadoNetoAsync(string? desde, string? hasta)
        => GetOrDefaultAsync<ResultadoNetoDto>($"/api/v1/gastos/resultado-neto?desde={Uri.EscapeDataString(desde ?? "")}&hasta={Uri.EscapeDataString(hasta ?? "")}");

    // --- Mercado Pago QR ---
    public Task<ConfigMercadoPagoDto?> ObtenerConfigMercadoPagoAsync()
        => GetOrDefaultAsync<ConfigMercadoPagoDto>("/api/v1/mercadopago/config");

    public async Task<(bool Ok, string Mensaje)> GuardarConfigMercadoPagoAsync(
        bool habilitado, string? accessToken, string? userId, string? externalPosId, string? externalStoreId)
    {
        var (ok, err) = await PutAsync("/api/v1/mercadopago/config",
            new { habilitado, accessToken, userId, externalPosId, externalStoreId });
        return ok ? (true, "Configuración de Mercado Pago guardada.") : (false, err ?? "Error al guardar config MP.");
    }

    public Task<(bool Ok, OrdenQrMercadoPagoDto? Data, string? Error)> CrearOrdenQrMercadoPagoAsync(
        decimal monto, string? titulo = null, string? externalPosId = null)
        => PostAsync<object, OrdenQrMercadoPagoDto>("/api/v1/mercadopago/orden-qr", new { monto, titulo, externalPosId });

    public Task<OrdenQrMercadoPagoDto?> ConsultarEstadoQrMercadoPagoAsync(string externalReference)
        => GetOrDefaultAsync<OrdenQrMercadoPagoDto>($"/api/v1/mercadopago/orden-qr/{Uri.EscapeDataString(externalReference)}/estado");
}
