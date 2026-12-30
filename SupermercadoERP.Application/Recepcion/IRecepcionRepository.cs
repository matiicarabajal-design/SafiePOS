namespace SupermercadoERP.Application.Recepcion;

public record ProductoRecepcionDto(
    long Id,
    string CodigoBarras,
    string Descripcion,
    string Marca,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal ImpuestoProvincialPorcentaje,
    decimal MargenPorcentaje,
    decimal PrecioVenta,
    decimal StockActual,
    long? CategoriaId,
    string UnidadMedida,
    decimal StockMinimo
);

public record RegistrarRecepcionDto(
    string CodigoBarras,
    string Descripcion,
    string? Marca,
    decimal CantidadRecibida,
    decimal CostoUnitario,
    bool AplicarIva,
    decimal IvaPorcentaje,
    decimal ImpuestoProvincialPorcentaje,
    decimal MargenPorcentaje,
    long? CategoriaId = null,
    string? UnidadMedida = null,
    decimal? StockMinimo = null,
    long SucursalId = 1
);

public record RegistrarRecepcionResultadoDto(
    long ProductoId,
    string CodigoBarras,
    decimal PrecioVenta,
    bool EsNuevo,
    string Mensaje
);

public interface IRecepcionRepository
{
    Task<ProductoRecepcionDto?> BuscarPorCodigoAsync(string codigo, long sucursalId = 1);
    Task<string?> GenerarCodigoInternoEan13Async();
    Task<RegistrarRecepcionResultadoDto> RegistrarAsync(RegistrarRecepcionDto dto, long usuarioId);
}
