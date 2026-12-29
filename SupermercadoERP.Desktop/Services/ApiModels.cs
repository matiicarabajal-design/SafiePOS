using System.Text.Json.Serialization;
using System;
using System.Collections.Generic;

namespace SupermercadoERP.Desktop.Services;

public record LoginResponse(
    string Token,
    long UsuarioId,
    string Username,
    string Rol,
    DateTimeOffset ExpiraEn
);

public record UsuarioResumenDto(
    long Id,
    string Username,
    string Rol,
    bool Activo
);

public record CrearUsuarioRequest(
    string Username,
    string Password,
    string Rol
);

public record ActualizarUsuarioRequest(
    string Rol,
    bool Activo
);

public record CrearUsuarioResponse(long Id);

public record CategoriaDto(
    long Id,
    string Nombre,
    bool Activo
);

public record CrearCategoriaRequest(string Nombre);

public record ActualizarCategoriaRequest(string Nombre, bool Activo);

public record CrearCategoriaResponse(long Id);

public record ProductoDto(
    long Id,
    string? CodigoBarras,
    string Descripcion,
    long CategoriaId,
    string? UnidadMedida,
    decimal PrecioVenta,
    decimal PrecioCosto,
    decimal IvaPorcentaje,
    bool Activo,
    decimal StockMinimo = 0m
);

public record CrearProductoRequest(
    long CategoriaId,
    string CodigoBarras,
    string Descripcion,
    string UnidadMedida,
    decimal PrecioVenta,
    decimal StockMinimo = 0m
);

public record ActualizarProductoRequest(
    long CategoriaId,
    string CodigoBarras,
    string Descripcion,
    string UnidadMedida,
    decimal PrecioVenta,
    bool Activo,
    decimal StockMinimo = 0m
);

public record ActualizarStockMinimoRequest(decimal StockMinimo);

public record CrearProductoResponse(long Id);

public record VentaItemRequest(
    long ProductoId,
    decimal Cantidad,
    decimal PrecioUnitario,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal Descuento = 0m
);

public record VentaPagoRequest(
    short MedioPagoId,
    decimal Monto,
    string? Referencia
);

public record RegistrarVentaRequest(
    long SucursalId,
    long CajaId,
    long UsuarioId,
    Guid IdempotencyKey,
    decimal Descuento,
    List<VentaItemRequest> Items,
    List<VentaPagoRequest> Pagos,
    long? ClienteId = null
);

public record RegistrarVentaResponse(
    long Id,
    decimal Subtotal,
    decimal Total
);

public record VentaResumenDto(
    long Id,
    long SucursalId,
    long CajaId,
    long UsuarioId,
    decimal Subtotal,
    decimal Descuento,
    decimal Total,
    string Estado,
    DateTimeOffset CreadoEn
);

public record VentaItemDetalleDto(
    long ProductoId,
    [property: JsonPropertyName("descripcionProducto")] string Descripcion,
    decimal Cantidad,
    decimal PrecioUnitario,
    decimal Subtotal,
    decimal Descuento = 0m,
    decimal CantidadDevuelta = 0m
)
{
    public bool TieneDescuento => Descuento > 0m;
    public bool TieneDevoluciones => CantidadDevuelta > 0m;
}

public record VentaPagoDetalleDto(
    short MedioPagoId,
    [property: JsonPropertyName("medioPago")] string MedioPagoNombre,
    decimal Monto,
    string? Referencia
);

public record VentaDetalleDto(
    long Id,
    long SucursalId,
    long CajaId,
    long UsuarioId,
    decimal Subtotal,
    decimal Descuento,
    decimal Total,
    string Estado,
    string EstadoFiscal,
    DateTimeOffset CreadoEn,
    List<VentaItemDetalleDto> Items,
    List<VentaPagoDetalleDto> Pagos,
    string? MotivoAnulacion = null,
    DateTimeOffset? AnuladaEn = null,
    string? AnuladaPorUsuario = null,
    decimal TotalDevuelto = 0m,
    long? ClienteId = null,
    string? ClienteNombre = null
)
{
    public bool TieneDevoluciones => TotalDevuelto > 0m;
    public bool TieneCliente => !string.IsNullOrWhiteSpace(ClienteNombre);
    public string AnuladaEnTexto => AnuladaEn.HasValue ? AnuladaEn.Value.ToLocalTime().ToString("dd/MM/yy HH:mm") : string.Empty;
}

public record CajaDto(
    long Id,
    long SucursalId,
    long UsuarioId,
    string Estado,
    decimal MontoInicial,
    decimal? MontoEsperado,
    decimal? MontoCierre,
    decimal? Diferencia,
    DateTimeOffset AbiertaEn,
    DateTimeOffset? CerradaEn,
    decimal VentasEfectivo = 0m,
    decimal DevolucionesEfectivo = 0m,
    decimal IngresosManuales = 0m,
    decimal EgresosManuales = 0m,
    List<ArqueoMedioPagoDto>? MediosPago = null,
    decimal CobrosCuentaCorrienteEfectivo = 0m
);

public record AbrirCajaRequest(
    long SucursalId,
    short NumeroCaja,
    long UsuarioId,
    decimal MontoInicial
);

public record AbrirCajaResponse(long Id);

public record CerrarCajaRequest(
    decimal MontoCierre
);

public record StockDto(
    long SucursalId,
    long ProductoId,
    decimal Cantidad,
    decimal StockMinimo
);

public record MovimientoStockDto(
    long Id,
    long SucursalId,
    long ProductoId,
    long UsuarioId,
    string Tipo,
    decimal Cantidad,
    long? ReferenciaId,
    string? Motivo,
    DateTimeOffset CreadoEn
);

public record RegistrarMovimientoStockRequest(
    long SucursalId,
    long ProductoId,
    long UsuarioId,
    string Tipo,
    decimal Cantidad,
    long? ReferenciaId,
    string? Motivo
);

public record RegistrarMovimientoStockResponse(long Id);

public record VentaPorMedioPagoDto(
    string MedioPago,
    int CantidadPagos,
    decimal Total
);

public record ResumenVentasDiarioDto(
    DateOnly Fecha,
    int CantidadVentas,
    int CantidadAnuladas,
    decimal TotalVendido,
    List<VentaPorMedioPagoDto> PorMedioPago
);

public record StockBajoDto(
    long ProductoId,
    string? CodigoBarras,
    string Descripcion,
    decimal CantidadActual,
    decimal StockMinimo,
    decimal Faltante = 0m,
    decimal UltimoCosto = 0m,
    long? UltimoProveedorId = null,
    string? UltimoProveedorNombre = null
);

public record ProveedorDto(
    long Id,
    string RazonSocial,
    string? Cuit,
    string? Telefono,
    string? Email,
    bool Activo
);

public record CrearProveedorRequest(
    string RazonSocial,
    string? Cuit,
    string? Telefono,
    string? Email
);

public record ActualizarProveedorRequest(
    string RazonSocial,
    string? Cuit,
    string? Telefono,
    string? Email,
    bool Activo
);

public record CrearProveedorResponse(long Id);

public record CompraItemRequest(
    long ProductoId,
    decimal Cantidad,
    decimal CostoUnitario
);

public record RegistrarCompraRequest(
    long SucursalId,
    long ProveedorId,
    long UsuarioId,
    string? NumeroComprobante,
    string? Observaciones,
    List<CompraItemRequest> Items
);

public record RegistrarCompraResponse(
    long Id,
    decimal Total
);

public record CompraResumenDto(
    long Id,
    long ProveedorId,
    string ProveedorNombre,
    string? NumeroComprobante,
    decimal Total,
    DateTimeOffset CreadoEn
);


public record AjustePreciosRequest(
    string Alcance,
    long? CategoriaId,
    long? ProveedorId,
    decimal Porcentaje,
    decimal Redondeo,
    string? Motivo,
    string? Marca = null
);

public record PreviewAjusteProductoDto(
    long ProductoId,
    string CodigoBarras,
    string Descripcion,
    decimal PrecioActual,
    decimal PrecioNuevo
)
{
    public decimal Diferencia => PrecioNuevo - PrecioActual;
}

public record AjustePreciosResultadoDto(
    int ProductosAfectados,
    long HistorialId,
    List<PreviewAjusteProductoDto> Detalle
);

public record HistorialAjustePreciosDto(
    long Id,
    string Usuario,
    string Alcance,
    string? FiltroNombre,
    decimal Porcentaje,
    decimal Redondeo,
    int ProductosAfectados,
    string? Motivo,
    DateTimeOffset CreadoEn
)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM/yy HH:mm");
}


public record AnularVentaRequest(string? Motivo);

public record RegistrarDevolucionItemRequest(long ProductoId, decimal Cantidad);

public record RegistrarDevolucionRequest(
    long? CajaId,
    short MedioPagoId,
    string Motivo,
    List<RegistrarDevolucionItemRequest> Items
);

public record RegistrarDevolucionResponse(
    long Id,
    long VentaId,
    decimal TotalReintegrado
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
    List<DevolucionItemDetalleDto> Items
)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM/yy HH:mm");
}


public record CrearMovimientoCajaRequest(
    string Tipo,
    string Categoria,
    decimal Monto,
    string Descripcion
);

public record CrearMovimientoCajaResponse(long Id);

public record MovimientoCajaDto(
    long Id,
    long CajaId,
    string Usuario,
    string Tipo,
    string Categoria,
    decimal Monto,
    string Descripcion,
    DateTimeOffset CreadoEn
)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM/yy HH:mm");
    public string MontoConSignoTexto => Tipo == "INGRESO" ? $"+${Monto:N2}" : $"-${Monto:N2}";
}

public record ArqueoMedioPagoDto(
    short MedioPagoId,
    string MedioPago,
    decimal Ventas,
    decimal Devoluciones,
    decimal Neto
);

public record ArqueoCajaDto(
    long CajaId,
    long SucursalId,
    short NumeroCaja,
    string Usuario,
    string Estado,
    decimal MontoInicial,
    decimal VentasEfectivo,
    decimal DevolucionesEfectivo,
    decimal IngresosManuales,
    decimal EgresosManuales,
    decimal MontoEsperadoEfectivo,
    decimal? MontoCierre,
    decimal? Diferencia,
    decimal TotalVentasNeto,
    DateTimeOffset AbiertaEn,
    DateTimeOffset? CerradaEn,
    List<ArqueoMedioPagoDto> MediosPago,
    List<MovimientoCajaDto> Movimientos,
    decimal CobrosCuentaCorrienteEfectivo = 0m
)
{
    public string AbiertaEnTexto => AbiertaEn.ToLocalTime().ToString("dd/MM/yy HH:mm");
    public string CerradaEnTexto => CerradaEn.HasValue ? CerradaEn.Value.ToLocalTime().ToString("dd/MM/yy HH:mm") : "En curso";
    public bool EstaCerrada => Estado == "CERRADA";
    public bool HayMovimientos => Movimientos.Count > 0;
}

public record CajaResumenDto(
    long Id,
    long SucursalId,
    short NumeroCaja,
    string Usuario,
    string Estado,
    decimal MontoInicial,
    decimal? MontoCierre,
    decimal? Diferencia,
    DateTimeOffset AbiertaEn,
    DateTimeOffset? CerradaEn
)
{
    public string AbiertaEnTexto => AbiertaEn.ToLocalTime().ToString("dd/MM HH:mm");
}


public record ClienteDto(
    long Id,
    string Nombre,
    string? DniCuit,
    string? Telefono,
    string? Email,
    string? Direccion,
    decimal LimiteCredito,
    decimal SaldoActual,
    bool Activo,
    DateTimeOffset CreadoEn
)
{
    public string LimiteTexto => LimiteCredito > 0m ? $"${LimiteCredito:N2}" : "Sin límite";
    public string EtiquetaPos => SaldoActual > 0m ? $"{Nombre} (Deuda: ${SaldoActual:N2})" : Nombre;
}

public record CrearClienteRequest(
    string Nombre,
    string? DniCuit,
    string? Telefono,
    string? Email,
    string? Direccion,
    decimal LimiteCredito
);

public record ActualizarClienteRequest(
    string Nombre,
    string? DniCuit,
    string? Telefono,
    string? Email,
    string? Direccion,
    decimal LimiteCredito,
    bool Activo
);

public record CrearClienteResponse(long Id);

public record MovimientoCuentaCorrienteDto(
    long Id,
    long ClienteId,
    long? VentaId,
    long? CajaId,
    string Usuario,
    string? MedioPago,
    string Tipo,
    decimal Monto,
    decimal SaldoAnterior,
    decimal SaldoPosterior,
    string Descripcion,
    DateTimeOffset CreadoEn
)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM/yy HH:mm");
    public string MontoConSignoTexto => (Tipo == "CARGO" || Tipo == "AJUSTE_DEBITO") ? $"+${Monto:N2}" : $"-${Monto:N2}";
}

public record RegistrarPagoClienteRequest(
    decimal Monto,
    short MedioPagoId,
    long? CajaId,
    string? Descripcion
);

public record AjustarSaldoClienteRequest(
    string Tipo,
    decimal Monto,
    string Descripcion
);

public record MovimientoClienteResultadoDto(
    long MovimientoId,
    long ClienteId,
    decimal SaldoAnterior,
    decimal SaldoPosterior
);

public record ResumenCuentaCorrienteDto(
    int TotalClientesActivos,
    int ClientesConDeuda,
    decimal DeudaTotal
);


public record ImportarProductosCsvRequest(
    string CsvContenido,
    long SucursalId = 1,
    bool ActualizarExistentes = true,
    bool ActualizarStock = false
);

public record ImportarProductoFilaDto(
    int Fila,
    string Accion,
    string CodigoBarras,
    string Descripcion,
    string Categoria,
    bool CategoriaNueva,
    string UnidadMedida,
    decimal PrecioCosto,
    decimal PrecioVenta,
    decimal IvaPorcentaje,
    decimal StockMinimo,
    decimal? StockNuevo,
    bool Activo,
    string? Error
)
{
    public string CategoriaTexto => CategoriaNueva ? $"{Categoria} (nueva)" : Categoria;
    public string StockTexto => StockNuevo.HasValue ? $"{StockNuevo.Value:0.###}" : "-";
    public string DetalleTexto => string.IsNullOrWhiteSpace(Error) ? "OK" : Error;
}

public record ImportarProductosResultadoDto(
    int Creados,
    int Actualizados,
    int Omitidos,
    int ConError,
    int CategoriasCreadas,
    List<ImportarProductoFilaDto> Detalle
);

public record PromocionDto(
    long Id,
    string Nombre,
    string Tipo,
    long? ProductoId,
    long? CategoriaId,
    decimal CantidadMinima,
    int? LlevaN,
    int? PagaM,
    decimal DescuentoPorcentaje,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    bool Activa
)
{
    public string ReglaTexto => Tipo == "NXM"
        ? $"{LlevaN ?? 2}x{PagaM ?? 1}"
        : $"{DescuentoPorcentaje:0.##}% desde {CantidadMinima:0.###} u.";

    public string VigenciaTexto => (VigenteDesde, VigenteHasta) switch
    {
        (null, null) => "Siempre",
        (DateOnly d, null) => $"Desde {d:dd/MM/yy}",
        (null, DateOnly h) => $"Hasta {h:dd/MM/yy}",
        (DateOnly d, DateOnly h) => $"{d:dd/MM/yy} - {h:dd/MM/yy}"
    };
}

public record CrearPromocionRequest(
    string Nombre,
    string Tipo,
    long? ProductoId,
    long? CategoriaId,
    decimal CantidadMinima,
    int? LlevaN,
    int? PagaM,
    decimal DescuentoPorcentaje,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta
);

public record LotePorVencerDto(
    long Id,
    long ProductoId,
    string Producto,
    string NumeroLote,
    DateOnly FechaVencimiento,
    decimal CantidadActual,
    int DiasRestantes,
    bool Vencido
)
{
    public string FechaVencimientoTexto => FechaVencimiento.ToString("dd/MM/yyyy");
    public string EstadoTexto => Vencido
        ? $"VENCIDO ({Math.Abs(DiasRestantes)}d)"
        : DiasRestantes == 0
            ? "Vence HOY"
            : $"En {DiasRestantes} día(s)";
}

public record CrearLoteRequest(
    long ProductoId,
    string NumeroLote,
    DateOnly FechaVencimiento,
    decimal CantidadActual,
    string? Observaciones
);

public record ListaPrecioDto(
    long Id,
    string Nombre,
    decimal AjustePorcentaje,
    bool EsDefault,
    bool Activa
)
{
    public string AjusteTexto => AjustePorcentaje == 0m
        ? "Base (0%)"
        : $"{AjustePorcentaje:+0.##;-0.##;0}%";

    public string EtiquetaPos => AjustePorcentaje == 0m
        ? Nombre
        : $"{Nombre} ({AjustePorcentaje:+0.##;-0.##;0}%)";

    public string DefaultTexto => EsDefault ? "Sí" : "No";
}

public record CrearListaPrecioRequest(
    string Nombre,
    decimal AjustePorcentaje,
    bool EsDefault = false
);

public record ConciliacionPagoDto(
    long Id,
    DateOnly Fecha,
    string MedioPago,
    string LoteTerminal,
    decimal MontoSistema,
    decimal MontoLiquidado,
    decimal Diferencia,
    string Estado,
    string Observaciones,
    string Usuario
)
{
    public string FechaTexto => Fecha.ToString("dd/MM/yyyy");
    public string EstadoTexto => Estado == "CONCILIADO" ? "Conciliado" : "Con diferencia";
    public string MontoSistemaTexto => $"$ {MontoSistema:N2}";
    public string MontoLiquidadoTexto => $"$ {MontoLiquidado:N2}";
    public string DiferenciaTexto => $"{Diferencia:+$ #,##0.00;-$ #,##0.00;$ 0.00}";
}

public record RegistrarConciliacionRequest(
    DateOnly Fecha,
    string MedioPago,
    string? LoteTerminal,
    decimal MontoSistema,
    decimal MontoLiquidado,
    string? Observaciones
);

public record RentabilidadProductoDto(
    long ProductoId,
    string Descripcion,
    string Categoria,
    decimal CantidadVendida,
    decimal VentaTotal,
    decimal CostoTotal,
    decimal Ganancia,
    decimal MargenPorcentaje
)
{
    public string VentaTexto => $"$ {VentaTotal:N2}";
    public string CostoTexto => $"$ {CostoTotal:N2}";
    public string GananciaTexto => $"$ {Ganancia:N2}";
    public string MargenTexto => $"{MargenPorcentaje:0.##}%";
}

public record RentabilidadCategoriaDto(
    string Categoria,
    decimal VentaTotal,
    decimal CostoTotal,
    decimal Ganancia,
    decimal MargenPorcentaje
)
{
    public string VentaTexto => $"$ {VentaTotal:N2}";
    public string GananciaTexto => $"$ {Ganancia:N2}";
    public string MargenTexto => $"{MargenPorcentaje:0.##}%";
}

public record RentabilidadReporteDto(
    DateOnly Desde,
    DateOnly Hasta,
    decimal TotalVentas,
    decimal TotalCostos,
    decimal GananciaTotal,
    decimal MargenGlobalPorcentaje,
    List<RentabilidadProductoDto> PorProducto,
    List<RentabilidadCategoriaDto> PorCategoria
);

public record BackupArchivoDto(
    string Nombre,
    long TamanoBytes,
    DateTime FechaUtc
)
{
    public string FechaLocalTexto => FechaUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
    public string TamanoTexto => TamanoBytes >= 1024 * 1024
        ? $"{TamanoBytes / (1024.0 * 1024.0):N2} MB"
        : $"{TamanoBytes / 1024.0:N1} KB";
}

public record BackupsListaResponse(
    string Carpeta,
    List<BackupArchivoDto> Archivos
);

public record CrearBackupResponse(
    string Archivo,
    string Mensaje
);

public record VerificarBackupResponse(
    bool Valido,
    string Detalle
);

public record DiagnosticoSistemaDto(
    DateTimeOffset FechaServidor,
    string SistemaOperativo,
    string DotnetVersion,
    string PostgresVersion,
    long TotalVentas,
    long TotalProductos,
    string CarpetaBackups,
    int CantidadBackups,
    string CarpetaLogs,
    List<string> UltimosLogs
);

public record ContingenciaFiscalItemDto(
    long Id,
    long VentaId,
    decimal TotalVenta,
    string Estado,
    int Intentos,
    string UltimoError,
    DateTimeOffset CreadoEn,
    DateTimeOffset ActualizadoEn
)
{
    public string VentaTexto => $"#{VentaId}";
    public string TotalTexto => $"$ {TotalVenta:N2}";
    public string ActualizadoTexto => ActualizadoEn.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    public string EstadoFondoHex => Estado == "EMITIDO" ? "#2610B981" : "#26F59E0B";
    public string EstadoTextoHex => Estado == "EMITIDO" ? "#34D399" : "#FBBF24";
}

public record ReintentarContingenciaResponse(
    int Emitidos,
    int Pendientes,
    string Mensaje
);

public record ProductoRecepcionDto(
    bool Encontrado,
    long Id,
    string CodigoBarras,
    string Descripcion,
    string Marca,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal ImpuestoProvincialPorcentaje,
    decimal MargenPorcentaje,
    decimal PrecioVenta,
    decimal StockActual
);

public record GenerarCodigoResponse(string CodigoBarras);

public record RecepcionRapidaRequest(
    string CodigoBarras,
    string Descripcion,
    string? Marca,
    decimal CantidadRecibida,
    decimal CostoUnitario,
    bool AplicarIva,
    decimal IvaPorcentaje,
    decimal ImpuestoProvincialPorcentaje,
    decimal MargenPorcentaje,
    long? CategoriaId = null
);

public record RecepcionRapidaResponse(
    long ProductoId,
    string CodigoBarras,
    decimal PrecioVenta,
    bool EsNuevo,
    string Mensaje
);

public record AlertaVencimientoConfigDto(
    int DiasAlerta,
    string? Mensaje = null
);

public record DashboardResumenDto(
    decimal VentasHoy,
    int CantidadVentasHoy,
    decimal TicketPromedio,
    int StockBajo,
    int LotesPorVencer,
    int LotesVencidos,
    int DiasAlerta
);
