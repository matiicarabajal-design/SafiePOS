namespace SupermercadoERP.Application.Ventas;

public record RegistrarVentaItemDto(
    long ProductoId,
    decimal Cantidad,
    decimal PrecioUnitario,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal Descuento = 0m
);

public record RegistrarVentaPagoDto(
    short MedioPagoId,
    decimal Monto,
    string? Referencia,
    long? TarjetaId = null
);

public record RegistrarVentaDto(
    long SucursalId,
    long CajaId,
    long UsuarioId,
    Guid IdempotencyKey,
    decimal Descuento,
    List<RegistrarVentaItemDto> Items,
    List<RegistrarVentaPagoDto> Pagos,
    long? ClienteId = null,
    long? ListaPrecioId = null
);

public record RegistrarVentaResultadoDto(
    long Id,
    decimal Subtotal,
    decimal Total,
    decimal Vuelto = 0m
);
