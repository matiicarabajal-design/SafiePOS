namespace SupermercadoERP.Application.Ventas;

public record VentaResumenDto(
    long Id,
    long SucursalId,
    long CajaId,
    long UsuarioId,
    decimal Subtotal,
    decimal Descuento,
    decimal Total,
    string Estado,
    DateTimeOffset CreadoEn,
    string? ClienteNombre = null,
    string? MediosPagoResumen = null
);

public record BuscarVentasFiltroDto(
    string? Busqueda = null,
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    string? Estado = null,
    short? MedioPagoId = null,
    long? ClienteId = null,
    int Page = 1,
    int PageSize = 50
);
