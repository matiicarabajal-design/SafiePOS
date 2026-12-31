namespace SupermercadoERP.Application.Reportes;

public record RentabilidadProductoDto(
    long ProductoId,
    string Descripcion,
    string Categoria,
    decimal CantidadVendida,
    decimal VentaTotal,
    decimal CostoTotal,
    decimal Ganancia,
    decimal MargenPorcentaje
);

public record RentabilidadCategoriaDto(
    string Categoria,
    decimal VentaTotal,
    decimal CostoTotal,
    decimal Ganancia,
    decimal MargenPorcentaje
);

public record RentabilidadResumenDto(
    DateOnly Desde,
    DateOnly Hasta,
    decimal TotalVentas,
    decimal TotalCostos,
    decimal GananciaTotal,
    decimal MargenGlobalPorcentaje,
    List<RentabilidadProductoDto> PorProducto,
    List<RentabilidadCategoriaDto> PorCategoria
);

public record LibroIvaVentaItemDto(
    DateTime CreadoEn,
    long VentaId,
    string Cliente,
    decimal NetoGravado,
    decimal IvaTotal,
    decimal Total,
    string TipoComprobante = "VENTA"
);

public record LibroIvaCompraItemDto(
    DateTime CreadoEn,
    long CompraId,
    string Proveedor,
    string Comprobante,
    decimal Total
);

public interface IReporteRepository
{
    Task<ResumenVentasDiarioDto> ObtenerResumenDiarioAsync(DateOnly fecha);
    Task<List<StockBajoDto>> ObtenerStockBajoAsync(long sucursalId = 1, bool incluirSinMinimo = false);
    Task<RentabilidadResumenDto> ObtenerRentabilidadAsync(DateOnly desde, DateOnly hasta);
    Task<List<LibroIvaVentaItemDto>> ObtenerLibroIvaVentasAsync(DateOnly desde, DateOnly hasta);
    Task<List<LibroIvaCompraItemDto>> ObtenerLibroIvaComprasAsync(DateOnly desde, DateOnly hasta);
}
