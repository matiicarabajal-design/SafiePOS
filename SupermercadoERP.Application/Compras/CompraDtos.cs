namespace SupermercadoERP.Application.Compras;

public record CompraItemDto(
    long ProductoId,
    decimal Cantidad,
    decimal CostoUnitario,
    decimal? NuevoPrecioVenta = null
);

public record AlertaMargenCompraDto(
    long ProductoId,
    string Descripcion,
    decimal CostoNuevo,
    decimal PrecioVentaActual
);

public record RegistrarCompraDto(
    long SucursalId,
    long ProveedorId,
    long UsuarioId,
    string? NumeroComprobante,
    string? Observaciones,
    List<CompraItemDto> Items,
    DateOnly? FechaVencimiento = null,
    bool EsCuentaCorriente = false
);

public record CompraResumenDto(
    long Id,
    long ProveedorId,
    string ProveedorNombre,
    string? NumeroComprobante,
    decimal Total,
    DateTimeOffset CreadoEn
);
