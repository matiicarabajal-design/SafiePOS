namespace SupermercadoERP.Application.Ventas;

public record AnularVentaRequestDto(
    string? Motivo,
    long? CajaId = null,
    string? ResolucionFiadoPagado = null,
    bool ConfirmarImpactoCajaAjena = false
);

public record RegistrarDevolucionItemDto(
    long ProductoId,
    decimal Cantidad
);

public record RegistrarDevolucionDto(
    long VentaId,
    long? CajaId,
    long UsuarioId,
    short MedioPagoId,
    string Motivo,
    List<RegistrarDevolucionItemDto> Items,
    string? ReferenciaReversa = null
);

public record DevolucionItemDetalleDto(
    long ProductoId,
    string DescripcionProducto,
    decimal Cantidad,
    decimal PrecioUnitario,
    decimal MontoReintegrado
);

public record DevolucionResumenDto(
    long Id,
    long VentaId,
    long? CajaId,
    string Usuario,
    string MedioPago,
    decimal TotalReintegrado,
    string Motivo,
    DateTimeOffset CreadoEn,
    List<DevolucionItemDetalleDto> Items,
    string? ReferenciaReversa = null
);

public record RegistrarDevolucionResultadoDto(
    long Id,
    long VentaId,
    decimal TotalReintegrado,
    decimal MontoDescontadoCuentaCorriente = 0m,
    decimal MontoReintegradoMedio = 0m
);

public record ContracargoPendienteDto(
    long Id,
    long VentaId,
    long? DevolucionId,
    short MedioPagoId,
    string MedioPago,
    decimal Monto,
    string? ReferenciaOriginal,
    string Estado,
    string? ReferenciaReversa,
    string? Observaciones,
    string CreadoPorUsuario,
    DateTimeOffset CreadoEn,
    string? ResueltoPorUsuario,
    DateTimeOffset? ResueltoEn
);

public record ResolverContracargoRequestDto(
    string ReferenciaReversa,
    string? Observaciones = null
);
