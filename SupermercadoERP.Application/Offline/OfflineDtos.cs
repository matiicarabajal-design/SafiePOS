using SupermercadoERP.Application.Promociones;
using SupermercadoERP.Application.Ventas;

namespace SupermercadoERP.Application.Offline;

public record ProductoSyncDto(
    long Id,
    string CodigoBarras,
    List<string> CodigosAlternativos,
    string Descripcion,
    long? CategoriaId,
    string UnidadMedida,
    decimal PrecioVenta,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    bool Activo,
    DateTimeOffset ActualizadoEn
);

public record SyncCatalogoResponseDto(
    DateTimeOffset ServidorEn,
    bool EsDelta,
    List<ProductoSyncDto> Productos,
    List<ListaPrecioDto> ListasPrecios,
    List<PromocionDto> Promociones,
    List<PromocionComboDto> Combos
);

public record SincronizarVentaOfflineRequestDto(
    RegistrarVentaDto Venta,
    string TerminalNombre,
    DateTimeOffset FechaHoraLocal,
    int SecuenciaLocal = 0
);

public record SincronizarVentaOfflineResultadoDto(
    string Estado, // SINCRONIZADA | YA_SINCRONIZADA | CONFLICTO
    long? VentaId,
    long? ConflictoId,
    string Mensaje,
    List<string>? Alertas = null
);

public record ConflictoOfflineDto(
    long Id,
    string TerminalNombre,
    long UsuarioId,
    string Username,
    long? CajaIdOriginal,
    Guid IdempotencyKey,
    decimal TotalEstimado,
    string Motivo,
    string Estado,
    string? ObservacionResolucion,
    DateTimeOffset CreadoEn,
    DateTimeOffset? ResueltoEn
);

public record ResolverConflictoOfflineRequestDto(
    string Accion, // RESUELTO | DESCARTADO
    string? Observacion
);
