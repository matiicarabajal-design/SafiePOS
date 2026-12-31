using Avalonia;
using Avalonia.Styling;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public record MedioPagoOpcion(short Id, string Nombre);
public record PagoPosItem(short MedioPagoId, string MedioPagoNombre, decimal Monto, long? TarjetaId = null, string? TarjetaNombre = null)
{
    public string EtiquetaDisplay => string.IsNullOrWhiteSpace(TarjetaNombre)
        ? MedioPagoNombre
        : $"{MedioPagoNombre} ({TarjetaNombre})";
}
public record CompraItemPos(
    long ProductoId,
    string Descripcion,
    decimal Cantidad,
    decimal CostoUnitario,
    decimal PrecioVentaActual = 0m,
    decimal? NuevoPrecioVenta = null)
{
    public decimal Subtotal => Cantidad * CostoUnitario;
    public decimal PrecioVentaEfectivo => NuevoPrecioVenta ?? PrecioVentaActual;
    public bool TieneAlertaPerdida => CostoUnitario > 0m && PrecioVentaEfectivo > 0m && CostoUnitario >= PrecioVentaEfectivo;
    public string EtiquetaPrecioVenta => NuevoPrecioVenta.HasValue
        ? $"→ PV ${NuevoPrecioVenta.Value:N2}"
        : (TieneAlertaPerdida ? $"⚠ PV ${PrecioVentaActual:N2}" : string.Empty);
}

public partial class MainWindowViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PuedeGestionOperativa))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeSupervisor))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    [NotifyPropertyChangedFor(nameof(PuedeAbrirPosDesdeBackOffice))]
    [NotifyPropertyChangedFor(nameof(BadgeRolBackOfficeTexto))]
    [NotifyPropertyChangedFor(nameof(SubtituloRolBackOfficeTexto))]
    [NotifyPropertyChangedFor(nameof(TextoBotonVolverBackOffice))]
    private bool _esSupervisor;

    public bool PuedeGestionOperativa => EsAdmin || EsSupervisor;

    private readonly TerminalConfig _terminal;
    private Guid? _ventaIdempotencyKey;
    private readonly ApiService _api;

    // --- Estado general ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeAdmin))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeSupervisor))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    private bool _estaAutenticado;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PuedeGestionOperativa))]
    [NotifyPropertyChangedFor(nameof(TituloPanelMantenimiento))]
    [NotifyPropertyChangedFor(nameof(SubtituloPanelMantenimiento))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeAdmin))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    [NotifyPropertyChangedFor(nameof(MostrarBotonIrAPosDesdeDashboard))]
    [NotifyPropertyChangedFor(nameof(PuedeAbrirPosDesdeBackOffice))]
    [NotifyPropertyChangedFor(nameof(MostrarAvisoModoCajeroOffAdmin))]
    [NotifyPropertyChangedFor(nameof(BadgeRolBackOfficeTexto))]
    [NotifyPropertyChangedFor(nameof(SubtituloRolBackOfficeTexto))]
    [NotifyPropertyChangedFor(nameof(TextoBotonVolverBackOffice))]
    private bool _esAdmin;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextoUsuarioPinActual))]
    private string _usuarioLogueado = string.Empty;

    [ObservableProperty]
    private string _mensajeEstado = string.Empty;

    [ObservableProperty]
    private bool _esError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextoTema))]
    private bool _esModoOscuro;

    public string TextoTema => EsModoOscuro ? "Claro" : "Oscuro";

    // --- Login ---
    [ObservableProperty]
    private string _username = "admin";

    [ObservableProperty]
    private string _password = string.Empty;

    // --- POS ---
    [ObservableProperty]
    private string _codigoBarrasInput = string.Empty;

    public ObservableCollection<ProductoDto> SugerenciasPos { get; } = new();

    [ObservableProperty]
    private bool _mostrarSugerenciasPos;

    public ObservableCollection<CartItemViewModel> Carrito { get; } = new();
    public bool CarritoEstaVacio => Carrito.Count == 0;

    public ObservableCollection<MedioPagoOpcion> MediosPago { get; } = new()
    {
        new(1, "EFECTIVO"),
        new(2, "DEBITO"),
        new(3, "CREDITO"),
        new(4, "QR"),
        new(5, "TRANSFERENCIA"),
        new(6, "CUENTA CORRIENTE")
    };

    [ObservableProperty]
    private MedioPagoOpcion _medioPagoSeleccionado;

    [ObservableProperty]
    private decimal _subtotalVenta;

    [ObservableProperty]
    private string _descuentoTexto = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarAdvertenciaTopeDniArca))]
    [NotifyPropertyChangedFor(nameof(TextoAdvertenciaTopeDniArca))]
    private decimal _totalVenta;

    public ObservableCollection<PagoPosItem> PagosCombinados { get; } = new();

    [ObservableProperty]
    private string _montoPagoTexto = string.Empty;

    public decimal TotalPagado => PagosCombinados.Sum(p => p.Monto);
    public decimal RestantePorPagar => Math.Max(0, TotalVenta - TotalPagado);
    public bool HayPagosCombinados => PagosCombinados.Count > 0;

    [ObservableProperty]
    private long? _ultimaVentaId;

    // --- Efectivo / Vuelto ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Vuelto))]
    private string _montoRecibidoTexto = string.Empty;

    public bool EsEfectivo => MedioPagoSeleccionado?.Nombre == "EFECTIVO";

    private static bool EsMedioPagoEfectivo(string? nombre) =>
        string.Equals(nombre?.Trim(), "EFECTIVO", StringComparison.OrdinalIgnoreCase);

    public decimal Vuelto
    {
        get
        {
            if (HayPagosCombinados)
            {
                var hayEfectivo = PagosCombinados.Any(p => EsMedioPagoEfectivo(p.MedioPagoNombre));
                var totalNoEfectivo = PagosCombinados.Where(p => !EsMedioPagoEfectivo(p.MedioPagoNombre)).Sum(p => p.Monto);
                if (!hayEfectivo || totalNoEfectivo > TotalVenta)
                    return 0m;
                return Math.Max(0m, Math.Round(TotalPagado - TotalVenta, 2, MidpointRounding.AwayFromZero));
            }

            if (!EsEfectivo) return 0;
            if (!TryParseDecimal(MontoRecibidoTexto, out var recibido))
                return 0;

            return Math.Max(0, recibido - TotalVenta);
        }
    }

    // --- Gestión de Caja ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HayCajaAbierta))]
    [NotifyPropertyChangedFor(nameof(EstadoCajaTexto))]
    [NotifyPropertyChangedFor(nameof(BotonCajaTexto))]
    [NotifyPropertyChangedFor(nameof(MostrarArqueoCiegoCajero))]
    [NotifyPropertyChangedFor(nameof(MostrarDetalleArqueoCaja))]
    private CajaDto? _cajaActual;

    public bool HayCajaAbierta => CajaActual is not null && string.Equals(CajaActual.Estado, "ABIERTA", StringComparison.OrdinalIgnoreCase);
    public bool CajaPerteneceAOtroUsuario => HayCajaAbierta && _api.UsuarioId > 0 && CajaActual!.UsuarioId != _api.UsuarioId;
    public string EstadoCajaTexto => !HayCajaAbierta
        ? $"{_terminal.Nombre} · CERRADA"
        : CajaPerteneceAOtroUsuario
            ? $"{_terminal.Nombre} · OTRO TURNO (#{CajaActual!.UsuarioId})"
            : $"{_terminal.Nombre} · ABIERTA (#{CajaActual!.Id})";
    public string BotonCajaTexto => HayCajaAbierta ? "Cerrar Caja" : "Abrir Caja";

    [ObservableProperty]
    private bool _mostrarPanelCaja;

    [ObservableProperty]
    private string _montoInicialCajaTexto = "0";

    [ObservableProperty]
    private string _montoCierreCajaTexto = string.Empty;

    [ObservableProperty]
    private string _resumenCierreTexto = string.Empty;

    // --- Gestión de Usuarios ---
    [ObservableProperty]
    private bool _mostrarPanelUsuarios;

    public ObservableCollection<UsuarioResumenDto> Usuarios { get; } = new();

    public ObservableCollection<string> RolesDisponibles { get; } = new() { "CAJERO", "SUPERVISOR", "ADMIN" };

    [ObservableProperty]
    private long? _usuarioEditandoId;

    [ObservableProperty]
    private string _usrUsername = string.Empty;

    [ObservableProperty]
    private string _usrPassword = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsrPuedeTenerPin))]
    private string _usrRolSeleccionado = "CAJERO";

    public bool UsrPuedeTenerPin =>
        string.Equals(UsrRolSeleccionado, "ADMIN", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(UsrRolSeleccionado, "SUPERVISOR", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private string _usrPinSupervisor = string.Empty;

    [ObservableProperty]
    private bool _usrActivo = true;

    [ObservableProperty]
    private string _tituloFormUsuario = "Nuevo Usuario";

    [ObservableProperty]
    private string _mensajeUsuario = string.Empty;

    // --- Gestión de Categorías ---
    [ObservableProperty]
    private bool _mostrarPanelCategorias;

    public ObservableCollection<CategoriaDto> Categorias { get; } = new();

    [ObservableProperty]
    private long? _categoriaEditandoId;

    [ObservableProperty]
    private string _catNombre = string.Empty;

    [ObservableProperty]
    private string _tituloFormCategoria = "Nueva Categoría";

    [ObservableProperty]
    private string _mensajeCategoria = string.Empty;

    // --- Gestión de Productos ---
    [ObservableProperty]
    private bool _mostrarPanelProductos;

    public ObservableCollection<ProductoDto> Productos { get; } = new();

    [ObservableProperty]
    private long? _productoEditandoId;

    [ObservableProperty]
    private string _prodCodigoBarras = string.Empty;

    [ObservableProperty]
    private string _prodDescripcion = string.Empty;

    [ObservableProperty]
    private string _prodUnidadMedida = "UN";

    [ObservableProperty]
    private string _prodPrecioVentaTexto = string.Empty;

    [ObservableProperty]
    private CategoriaDto? _prodCategoriaSeleccionada;

    [ObservableProperty]
    private string _tituloFormProducto = "Nuevo Producto";

    [ObservableProperty]
    private string _mensajeProducto = string.Empty;

    // --- Gestión de Stock ---
    [ObservableProperty]
    private bool _mostrarPanelStock;

    [ObservableProperty]
    private int _stockTabIndex;

    [ObservableProperty]
    private ProductoDto? _stockProductoSeleccionado;

    [ObservableProperty]
    private string _stockActualTexto = "Seleccioná un producto";

    public ObservableCollection<MovimientoStockDto> MovimientosStock { get; } = new();

    public ObservableCollection<string> TiposMovimientoStock { get; } = new()
    {
        "COMPRA",
        "AJUSTE",
        "MERMA",
        "DEVOLUCION"
    };

    [ObservableProperty]
    private string _stockTipoSeleccionado = "COMPRA";

    [ObservableProperty]
    private string _stockCantidadTexto = string.Empty;

    [ObservableProperty]
    private string _stockMotivoTexto = string.Empty;

    [ObservableProperty]
    private string _mensajeStock = string.Empty;

    // --- Historial de Ventas ---
    [ObservableProperty]
    private bool _mostrarPanelVentas;

    public ObservableCollection<VentaResumenDto> VentasRecientes { get; } = new();

    [ObservableProperty]
    private VentaDetalleDto? _ventaSeleccionadaDetalle;

    [ObservableProperty]
    private string _mensajeVentas = string.Empty;

    // --- Reportes ---
    [ObservableProperty]
    private bool _mostrarPanelReportes;

    [ObservableProperty]
    private string _fechaReporteTexto = DateTime.Now.ToString("yyyy-MM-dd");

    [ObservableProperty]
    private ResumenVentasDiarioDto? _resumenDiario;

    public ObservableCollection<StockBajoDto> StockBajo { get; } = new();

    [ObservableProperty]
    private string _mensajeReportes = string.Empty;

    // --- Proveedores y Compras ---
    [ObservableProperty]
    private bool _mostrarPanelCompras;

    public ObservableCollection<ProveedorDto> Proveedores { get; } = new();
    public ObservableCollection<CompraResumenDto> ComprasRecientes { get; } = new();
    public ObservableCollection<CompraItemPos> ItemsCompra { get; } = new();

    [ObservableProperty]
    private ProveedorDto? _compraProveedorSeleccionado;

    [ObservableProperty]
    private string _compraNumeroComprobante = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarAlertaPerdidaCompra))]
    [NotifyPropertyChangedFor(nameof(TextoAlertaPerdidaCompra))]
    private ProductoDto? _compraProductoSeleccionado;

    [ObservableProperty]
    private string _compraCantidadTexto = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarAlertaPerdidaCompra))]
    [NotifyPropertyChangedFor(nameof(TextoAlertaPerdidaCompra))]
    private string _compraCostoTexto = string.Empty;

    [ObservableProperty]
    private string _compraNuevoPrecioVentaTexto = string.Empty;

    public bool MostrarAlertaPerdidaCompra
    {
        get
        {
            if (CompraProductoSeleccionado is null) return false;
            if (!TryParseDecimal(CompraCostoTexto, out var costo) || costo <= 0m) return false;
            return costo >= CompraProductoSeleccionado.PrecioVenta;
        }
    }

    public string TextoAlertaPerdidaCompra
    {
        get
        {
            if (!MostrarAlertaPerdidaCompra || CompraProductoSeleccionado is null) return string.Empty;
            TryParseDecimal(CompraCostoTexto, out var costo);
            var sugerido = CalcularPrecioSugeridoPorCosto(CompraProductoSeleccionado, costo);
            return $"⚠ Venta a pérdida: costo ${costo:N2} ≥ P. Venta actual ${CompraProductoSeleccionado.PrecioVenta:N2} (sugerido ${sugerido:N2})";
        }
    }

    private static decimal CalcularPrecioSugeridoPorCosto(ProductoDto prod, decimal costoNuevo)
    {
        var factor = (prod.PrecioCosto > 0m && prod.PrecioVenta > prod.PrecioCosto)
            ? (prod.PrecioVenta / prod.PrecioCosto)
            : 1.30m;
        return Math.Round(costoNuevo * factor, 2, MidpointRounding.AwayFromZero);
    }

    partial void OnCompraProductoSeleccionadoChanged(ProductoDto? value)
    {
        CompraNuevoPrecioVentaTexto = string.Empty;
    }

    partial void OnCompraCostoTextoChanged(string value)
    {
        if (MostrarAlertaPerdidaCompra && CompraProductoSeleccionado is not null &&
            string.IsNullOrWhiteSpace(CompraNuevoPrecioVentaTexto) &&
            TryParseDecimal(value, out var costo) && costo > 0m)
        {
            CompraNuevoPrecioVentaTexto = CalcularPrecioSugeridoPorCosto(CompraProductoSeleccionado, costo)
                .ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    [ObservableProperty]
    private decimal _totalCompra;

    [ObservableProperty]
    private string _mensajeCompras = string.Empty;

    [ObservableProperty]
    private long? _proveedorEditandoId;

    [ObservableProperty]
    private string _provRazonSocial = string.Empty;

    [ObservableProperty]
    private string _provCuit = string.Empty;

    [ObservableProperty]
    private string _provTelefono = string.Empty;

    [ObservableProperty]
    private string _provEmail = string.Empty;

    [ObservableProperty]
    private string _tituloFormProveedor = "Nuevo Proveedor";

    [ObservableProperty]
    private string _mensajeProveedor = string.Empty;

    public MainWindowViewModel()
        : this(TerminalConfigService.CargarOCrear())
    {
    }

    public MainWindowViewModel(TerminalConfig terminal, ApiService? apiService = null)
    {
        _terminal = terminal;
        _api = apiService ?? new ApiService(_terminal.ApiUrl, _terminal.ServerCertThumbprint);
        _api.EstadoConexionCambiado += ActualizarEstadoConexionDesdeApi;
        _api.SesionExpirada += () =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                CerrarSesion();
                MostrarError("Tu sesión expiró. Volvé a iniciar sesión.");
            });
        };
        _api.ErrorDeRedOApi += msg =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => MostrarError(msg));
        };
        _ = VerificarSetupInicialAsync();
        if (apiService is null)
            IniciarMonitorConexion();
        _medioPagoSeleccionado = MediosPago[0];
        Carrito.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (CartItemViewModel it in e.NewItems)
                    it.OnChanged = () => { RecalcularTotal(); GuardarEstadoPosLocal(); };
            if (e.OldItems is not null)
                foreach (CartItemViewModel it in e.OldItems)
                    it.OnChanged = null;
            RecalcularTotal();
            OnPropertyChanged(nameof(CarritoEstaVacio));
            MarcarActividadPos();
            GuardarEstadoPosLocal();
        };
        PagosCombinados.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TotalPagado));
            OnPropertyChanged(nameof(RestantePorPagar));
            OnPropertyChanged(nameof(HayPagosCombinados));
            OnPropertyChanged(nameof(Vuelto));
            OnPropertyChanged(nameof(MostrarSelectorClientePos));
            OnPropertyChanged(nameof(MostrarSelectorClienteExpandidoPos));
            _ = CargarClientesPosSiNecesarioAsync();
            GuardarEstadoPosLocal();
        };
        ListasPrecios.CollectionChanged += (_, _) => OnPropertyChanged(nameof(MostrarSelectorListaPreciosPos));
    }

    partial void OnDescuentoTextoChanged(string value)
    {
        RecalcularTotal();
    }

    partial void OnCodigoBarrasInputChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            MarcarActividadPos();
        ActualizarSugerenciasPos(value);
    }

    private void ActualizarSugerenciasPos(string texto)
    {
        SugerenciasPos.Clear();
        var q = (texto ?? string.Empty).Trim();
        if (q.Length < 2)
        {
            MostrarSugerenciasPos = false;
            return;
        }

        var coincidencias = Productos
            .Where(p => p.Activo &&
                        (p.Descripcion.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                         (!string.IsNullOrWhiteSpace(p.CodigoBarras) &&
                          p.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase))))
            .Take(6);

        foreach (var prod in coincidencias)
            SugerenciasPos.Add(prod);

        MostrarSugerenciasPos = SugerenciasPos.Count > 0;
        SugerenciaSeleccionadaPos = SugerenciasPos.Count > 0 ? SugerenciasPos[0] : null;
    }

    partial void OnMedioPagoSeleccionadoChanged(MedioPagoOpcion value)
    {
        OnPropertyChanged(nameof(EsMedioEfectivo));
        OnPropertyChanged(nameof(EsMedioDebito));
        OnPropertyChanged(nameof(EsMedioCredito));
        OnPropertyChanged(nameof(EsMedioQr));
        OnPropertyChanged(nameof(EsMedioCtaCte));
        ActualizarTarjetasParaMedioActual();
        OnPropertyChanged(nameof(MostrarSelectorClientePos));
        OnPropertyChanged(nameof(MostrarSelectorClienteExpandidoPos));
        OnPropertyChanged(nameof(MostrarBloqueQrMpPos));
        _ = CargarClientesPosSiNecesarioAsync();
        OnPropertyChanged(nameof(EsEfectivo));
        OnPropertyChanged(nameof(Vuelto));
        MarcarActividadPos();
    }

    partial void OnStockProductoSeleccionadoChanged(ProductoDto? value)
    {
        _ = CargarStockProductoAsync(value);
    }

    [RelayCommand]
    private void AlternarTema()
    {
        EsModoOscuro = !EsModoOscuro;
        if (Avalonia.Application.Current is not null)
        {
            Avalonia.Application.Current.RequestedThemeVariant = EsModoOscuro
                ? ThemeVariant.Dark
                : ThemeVariant.Light;
        }
    }

    [RelayCommand]
    private void CerrarModales()
    {
        MostrarModalConsultaPrecio = false;
        CerrarTodosLosModales();
    }

    private void CerrarTodosLosModales()
    {
        MostrarPanelCaja = false;
        MostrarPanelUsuarios = false;
        MostrarPanelCategorias = false;
        MostrarPanelProductos = false;
        MostrarPanelStock = false;
        MostrarPanelVentas = false;
        MostrarPanelReportes = false;
        MostrarPanelCompras = false;
        MostrarPanelClientes = false;
        MostrarPanelFiscal = false;
        MostrarPanelMantenimiento = false;
        MostrarPanelDashboard = false;
        MostrarPanelAuditoria = false;
        MostrarPanelGuia = false;
    }

    [RelayCommand]
    private async Task IniciarSesionAsync()
    {
        LimpiarMensaje();
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            MostrarError("Ingresá usuario y contraseña.");
            return;
        }

        var res = await _api.LoginAsync(Username.Trim(), Password);
        if (res is null)
        {
            MostrarError(_api.UltimoErrorLogin ?? "Credenciales inválidas o API sin conexión.");
            return;
        }

        if (res.DebeCambiarPassword)
        {
            _loginPendienteCambioPassword = res;
            CambioPwdActual = Password;
            CambioPwdNueva = string.Empty;
            CambioPwdConfirmar = string.Empty;
            MensajeCambioPassword = string.Empty;
            Password = string.Empty;
            RequiereCambioPassword = true;
            return;
        }

        Password = string.Empty;
        await CompletarIngresoPostLoginAsync(res);
    }

    private async Task CompletarIngresoPostLoginAsync(LoginResponse res)
    {
        UsuarioLogueado = $"{res.Username} ({res.Rol})";
        EsAdmin = string.Equals(res.Rol, "ADMIN", StringComparison.OrdinalIgnoreCase);
        EsSupervisor = string.Equals(res.Rol, "SUPERVISOR", StringComparison.OrdinalIgnoreCase);
        AdminEnVistaPos = false;
        GuiaForzarVistaPos = false;
        EstaAutenticado = true;

        await ActualizarEstadoCajaAsync();
        await CargarProductosAsync();
        await CargarTarjetasPosAsync();
        await CargarPromocionesAsync();
        await CargarCombosAsync();
        await CargarConfiguracionOperativaAsync();
        RestaurarEstadoPosLocal();
        ActualizarContadoresOffline();
        GuardarSnapshotSesionOfflineSiCorresponde();
        _ = SincronizarCatalogoOfflineAsync(forzar: true);
        _ = SincronizarColaOfflineAsync();
        _ = EnviarHeartbeatMonitorAsync();

        if (EsAdmin)
        {
            _ = ActualizarContadorStockBajoAsync();
            MostrarPanelDashboard = true;
            await CargarDashboardAsync();
        }
        else if (EsSupervisor)
        {
            _ = ActualizarContadorStockBajoAsync();
            await CargarResumenSupervisorAsync();
        }

        IntentarIniciarGuiaPrimerIngreso(res.Username, res.Rol);

        if (CajaPerteneceAOtroUsuario)
        {
            MostrarError($"Atención: {_terminal.Nombre} tiene un turno abierto por el usuario #{CajaActual!.UsuarioId}. Debe cerrarse antes de cobrar.");
        }
        else
        {
            MostrarOk(HayCajaAbierta
                ? $"Sesión iniciada en {_terminal.Nombre}. Turno #{CajaActual!.Id} abierto."
                : $"Sesión iniciada en {_terminal.Nombre}. Caja cerrada.");
        }
    }

    [RelayCommand]
    private void CerrarSesion()
    {
        EstaAutenticado = false;
        RequiereCambioPassword = false;
        HayCobroPendienteReintento = false;
        MensajeCobroPendiente = string.Empty;
        EsAdmin = false;
        EsSupervisor = false;
        AdminEnVistaPos = false;
        GuiaForzarVistaPos = false;
        GuiaActiva = false;
        MostrarPanelGuia = false;
        CerrarTodosLosModales();
        _ventaIdempotencyKey = null;
        Carrito.Clear();
        PagosCombinados.Clear();
        TipoDescuentoSeleccionado = "$";
        DescuentoTexto = "0";
        MontoPagoTexto = string.Empty;
        SugerenciasPos.Clear();
        MostrarSugerenciasPos = false;
        Usuarios.Clear();
        Categorias.Clear();
        Productos.Clear();
        MovimientosStock.Clear();
        VentasRecientes.Clear();
        StockBajo.Clear();
        Proveedores.Clear();
        ComprasRecientes.Clear();
        ItemsCompra.Clear();
        ResumenDiario = null;
        VentaSeleccionadaDetalle = null;
        UltimaVentaId = null;
        StockProductoSeleccionado = null;
        ProdCategoriaSeleccionada = null;
        CodigoBarrasInput = string.Empty;
        MontoRecibidoTexto = string.Empty;
        UsuarioLogueado = string.Empty;
        CajaActual = null;
        ResumenCierreTexto = string.Empty;
        LimpiarMensaje();
    }

    // --- Comandos de Usuarios ---
    [RelayCommand]
    private async Task AbrirPanelUsuariosAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        MensajeUsuario = string.Empty;
        LimpiarFormUsuario();
        await CargarUsuariosAsync();
        MostrarPanelUsuarios = true;
    }

    [RelayCommand]
    private void CerrarPanelUsuarios()
    {
        MostrarPanelUsuarios = false;
    }

    private async Task CargarUsuariosAsync()
    {
        var lista = await _api.ObtenerUsuariosAsync();
        Usuarios.Clear();
        foreach (var u in lista)
            Usuarios.Add(u);
    }

    [RelayCommand]
    private void NuevoUsuario()
    {
        LimpiarFormUsuario();
        MensajeUsuario = string.Empty;
    }

    [RelayCommand]
    private void EditarUsuario(UsuarioResumenDto? usr)
    {
        if (usr is null) return;
        UsuarioEditandoId = usr.Id;
        TituloFormUsuario = $"Editando Usuario #{usr.Id}";
        UsrUsername = usr.Username;
        UsrPassword = string.Empty;
        UsrPinSupervisor = string.Empty;
        UsrRolSeleccionado = usr.Rol.ToUpperInvariant();
        UsrActivo = usr.Activo;
        MensajeUsuario = string.Empty;
    }

    [RelayCommand]
    private async Task GuardarUsuarioAsync()
    {
        MensajeUsuario = string.Empty;

        var pinIngresado = UsrPinSupervisor.Trim();
        if (UsrPuedeTenerPin && !string.IsNullOrEmpty(pinIngresado))
        {
            if (pinIngresado.Length < 4 || pinIngresado.Length > 10 || !pinIngresado.All(char.IsDigit))
            {
                MensajeUsuario = "El PIN de supervisor debe tener entre 4 y 10 dígitos numéricos.";
                return;
            }
        }

        if (UsuarioEditandoId is null)
        {
            if (string.IsNullOrWhiteSpace(UsrUsername))
            {
                MensajeUsuario = "Username obligatorio.";
                return;
            }

            var (pwdValida, pwdError) = PasswordPolicyHelper.Validar(UsrPassword);
            if (!pwdValida)
            {
                MensajeUsuario = pwdError!;
                return;
            }

            var (ok, id, error) = await _api.CrearUsuarioAsync(
                new CrearUsuarioRequest(UsrUsername.Trim(), UsrPassword, UsrRolSeleccionado));

            if (!ok)
            {
                MensajeUsuario = $"Error al crear usuario: {error}";
                return;
            }

            var pinGuardado = false;
            if (UsrPuedeTenerPin && !string.IsNullOrEmpty(pinIngresado) && id.HasValue)
            {
                var (okPin, msgPin) = await _api.ConfigurarPinSupervisorParaUsuarioAsync(id.Value, pinIngresado);
                if (!okPin)
                {
                    await CargarUsuariosAsync();
                    MensajeUsuario = $"Usuario #{id} creado, pero error al asignar PIN: {msgPin}";
                    return;
                }
                pinGuardado = true;
            }

            await CargarUsuariosAsync();
            LimpiarFormUsuario();
            MensajeUsuario = pinGuardado
                ? $"Usuario #{id} creado con PIN de supervisor asignado."
                : $"Usuario #{id} creado correctamente.";
        }
        else
        {
            var id = UsuarioEditandoId.Value;
            var (ok, error) = await _api.ActualizarUsuarioAsync(
                id, new ActualizarUsuarioRequest(UsrRolSeleccionado, UsrActivo));

            if (!ok)
            {
                MensajeUsuario = $"Error al actualizar usuario: {error}";
                return;
            }

            if (!string.IsNullOrWhiteSpace(UsrPassword))
            {
                var (pwdValida, pwdError) = PasswordPolicyHelper.Validar(UsrPassword);
                if (!pwdValida)
                {
                    MensajeUsuario = pwdError!;
                    return;
                }

                var (okPwd, errPwd) = await _api.CambiarPasswordUsuarioAsync(id, UsrPassword);
                if (!okPwd)
                {
                    MensajeUsuario = $"Usuario actualizado, pero error al cambiar contraseña: {errPwd}";
                    await CargarUsuariosAsync();
                    return;
                }
            }

            var pinGuardado = false;
            if (UsrPuedeTenerPin && !string.IsNullOrEmpty(pinIngresado))
            {
                var (okPin, msgPin) = await _api.ConfigurarPinSupervisorParaUsuarioAsync(id, pinIngresado);
                if (!okPin)
                {
                    MensajeUsuario = $"Usuario actualizado, pero error al asignar PIN: {msgPin}";
                    await CargarUsuariosAsync();
                    return;
                }
                pinGuardado = true;
            }

            await CargarUsuariosAsync();
            LimpiarFormUsuario();
            MensajeUsuario = pinGuardado
                ? $"Usuario #{id} actualizado con nuevo PIN de supervisor."
                : $"Usuario #{id} actualizado correctamente.";
        }
    }

    private void LimpiarFormUsuario()
    {
        UsuarioEditandoId = null;
        TituloFormUsuario = "Nuevo Usuario";
        UsrUsername = string.Empty;
        UsrPassword = string.Empty;
        UsrPinSupervisor = string.Empty;
        UsrRolSeleccionado = "CAJERO";
        UsrActivo = true;
    }

    // --- Comandos de Caja ---
    private async Task ActualizarEstadoCajaAsync()
    {
        CajaActual = await _api.ObtenerCajaAbiertaAsync(sucursalId: _terminal.SucursalId, numeroCaja: _terminal.NumeroCaja);
    }

    [RelayCommand]
    private async Task AlternarPanelCajaAsync()
    {
        LimpiarMensaje();
        var abrir = !MostrarPanelCaja;
        CerrarTodosLosModales();
        if (abrir) NotificarInteraccionGuia("ABRIR_CAJA");
        ResumenCierreTexto = string.Empty;
        await ActualizarEstadoCajaAsync();
        if (abrir)
            await CargarDatosCajaAvanzadaAsync();
        MostrarPanelCaja = abrir;
    }

    [RelayCommand]
    private void CerrarPanelCaja()
    {
        MostrarPanelCaja = false;
    }

    [RelayCommand]
    private async Task ConfirmarAbrirCajaAsync()
    {
        LimpiarMensaje();
        if (!TryParseDecimal(MontoInicialCajaTexto, out var montoInicial) || montoInicial < 0)
        {
            MostrarError("Ingresá un monto inicial válido (>= 0).");
            return;
        }

        var (ok, cajaId, error) = await _api.AbrirCajaAsync(
            new AbrirCajaRequest(SucursalId: _terminal.SucursalId, NumeroCaja: _terminal.NumeroCaja, UsuarioId: _api.UsuarioId, MontoInicial: montoInicial));

        if (!ok || cajaId is null)
        {
            MostrarError($"No se pudo abrir la caja: {error}");
            return;
        }

        await ActualizarEstadoCajaAsync();
        await CargarDatosCajaAvanzadaAsync();
        MontoInicialCajaTexto = "0";
        MostrarPanelCaja = false;
        MostrarOk($"Caja #{cajaId} abierta con monto inicial ${montoInicial:N2}.");
    }

    [RelayCommand]
    private async Task ConfirmarCerrarCajaAsync()
    {
        LimpiarMensaje();
        if (CajaActual is null)
        {
            MostrarError("No hay una caja abierta para cerrar.");
            return;
        }

        ActualizarContadoresOffline();
        if (CantidadVentasOfflinePendientes > 0)
        {
            MostrarError($"No podés cerrar la caja todavía: tenés {CantidadVentasOfflinePendientes} venta(s) offline pendientes de sincronizar. Tocá 'Sincronizar ahora' primero.");
            return;
        }

        if (!TryParseDecimal(MontoCierreCajaTexto, out var montoCierre) || montoCierre < 0)
        {
            MostrarError("Ingresá un efectivo contado válido (>= 0).");
            return;
        }

        var cajaId = CajaActual.Id;
        var (ok, data, error) = await _api.CerrarCajaAsync(cajaId, new CerrarCajaRequest(montoCierre));
        if (!ok || data is null)
        {
            MostrarError($"No se pudo cerrar la caja: {error}");
            return;
        }

        ResumenCierreTexto = $"Caja #{cajaId} cerrada — Inicial: ${data.MontoInicial:N2} | Ventas efvo: ${data.VentasEfectivo:N2} | Devol.: -${data.DevolucionesEfectivo:N2} | Cta.Cte.: +${data.CobrosCuentaCorrienteEfectivo:N2} | Ing.: +${data.IngresosManuales:N2} | Egr.: -${data.EgresosManuales:N2} | Esperado: ${data.MontoEsperado:N2} | Contado: ${data.MontoCierre:N2} | Dif.: ${data.Diferencia:N2}";
        CajaActual = null;
        MontoCierreCajaTexto = string.Empty;
        await CargarArqueoPorIdAsync(cajaId);
        await CargarDatosCajaAvanzadaAsync();
        MostrarOk(ResumenCierreTexto);
    }

    // --- Comandos de Categorías ---
    private async Task CargarCategoriasAsync()
    {
        var lista = await _api.ObtenerCategoriasAsync();
        Categorias.Clear();
        foreach (var c in lista)
            Categorias.Add(c);
    }

    [RelayCommand]
    private async Task AbrirPanelCategoriasAsync()
    {
        if (!PuedeGestionOperativa) return;
        await AbrirPanelProductosAsync();
        ProductosTabIndex = 4; // Categorías y EANs (unificado en Productos)
    }

    [RelayCommand]
    private void CerrarPanelCategorias()
    {
        MostrarPanelCategorias = false;
    }

    [RelayCommand]
    private void NuevaCategoria()
    {
        LimpiarFormCategoria();
        MensajeCategoria = string.Empty;
    }

    [RelayCommand]
    private void EditarCategoria(CategoriaDto? cat)
    {
        if (cat is null) return;
        CategoriaEditandoId = cat.Id;
        TituloFormCategoria = $"Editando Categoría #{cat.Id}";
        CatNombre = cat.Nombre;
        MensajeCategoria = string.Empty;
    }

    [RelayCommand]
    private async Task GuardarCategoriaAsync()
    {
        MensajeCategoria = string.Empty;
        if (string.IsNullOrWhiteSpace(CatNombre))
        {
            MensajeCategoria = "El nombre de la categoría es obligatorio.";
            return;
        }

        if (CategoriaEditandoId is null)
        {
            var (ok, id, error) = await _api.CrearCategoriaAsync(new CrearCategoriaRequest(CatNombre.Trim()));
            if (!ok)
            {
                MensajeCategoria = $"Error al crear: {error}";
                return;
            }

            await CargarCategoriasAsync();
            LimpiarFormCategoria();
            MensajeCategoria = $"Categoría #{id} creada correctamente.";
        }
        else
        {
            var id = CategoriaEditandoId.Value;
            var (ok, error) = await _api.ActualizarCategoriaAsync(id, new ActualizarCategoriaRequest(CatNombre.Trim(), Activo: true));
            if (!ok)
            {
                MensajeCategoria = $"Error al actualizar: {error}";
                return;
            }

            await CargarCategoriasAsync();
            LimpiarFormCategoria();
            MensajeCategoria = $"Categoría #{id} actualizada correctamente.";
        }
    }

    [RelayCommand]
    private async Task EliminarCategoriaAsync(CategoriaDto? cat)
    {
        if (cat is null) return;
        MensajeCategoria = string.Empty;

        var (ok, error) = await _api.EliminarCategoriaAsync(cat.Id);
        if (!ok)
        {
            MensajeCategoria = $"Error al eliminar: {error}";
            return;
        }

        await CargarCategoriasAsync();
        if (CategoriaEditandoId == cat.Id)
            LimpiarFormCategoria();
        MensajeCategoria = $"Categoría #{cat.Id} eliminada.";
    }

    private void LimpiarFormCategoria()
    {
        CategoriaEditandoId = null;
        TituloFormCategoria = "Nueva Categoría";
        CatNombre = string.Empty;
    }

    // --- Comandos de Productos ---
    [RelayCommand]
    private async Task AbrirPanelProductosAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        NotificarInteraccionGuia("ABRIR_PRODUCTOS");
        MensajeProducto = string.Empty;
        await CargarCategoriasAsync();
        await CargarProductosAsync();
        await BuscarCatalogoServidorAsync(resetPagina: true);
        await CargarDatosAjustePreciosAsync();
        await CargarPromocionesAsync();
        await CargarListasPreciosAsync();
        await CargarLotesPorVencerAsync();
        ActualizarListaEtiquetas();
        LimpiarFormProducto();
        MostrarPanelProductos = true;
    }

    [RelayCommand]
    private void CerrarPanelProductos()
    {
        MostrarPanelProductos = false;
    }

    private async Task CargarProductosAsync()
    {
        var lista = await _api.ObtenerProductosAsync();
        Productos.Clear();
        foreach (var p in lista)
            Productos.Add(p);
        ActualizarCatalogoFiltrado();
    }

    [RelayCommand]
    private async Task EditarProductoAsync(ProductoDto? prod)
    {
        if (prod is null || !PuedeGestionOperativa) return;
        await CargarProductoEnRecepcionAsync(prod);
    }

    [ObservableProperty] private bool _mostrarConfirmarEliminarProducto;
    [ObservableProperty] private string _textoConfirmarEliminarProducto = string.Empty;
    private ProductoDto? _productoPendienteEliminar;

    [RelayCommand]
    private void EliminarProducto(ProductoDto? prod)
    {
        if (prod is null || !PuedeGestionOperativa) return;
        _productoPendienteEliminar = prod;
        TextoConfirmarEliminarProducto = $"¿Desactivar '{prod.Descripcion}' ({prod.CodigoBarras})? Dejará de aparecer en el catálogo y en el POS.";
        MostrarConfirmarEliminarProducto = true;
    }

    [RelayCommand]
    private void CancelarEliminarProducto()
    {
        _productoPendienteEliminar = null;
        MostrarConfirmarEliminarProducto = false;
        TextoConfirmarEliminarProducto = string.Empty;
    }

    [RelayCommand]
    private async Task ConfirmarEliminarProductoAsync()
    {
        var prod = _productoPendienteEliminar;
        MostrarConfirmarEliminarProducto = false;
        _productoPendienteEliminar = null;
        TextoConfirmarEliminarProducto = string.Empty;

        if (prod is null || !PuedeGestionOperativa) return;
        MensajeProducto = string.Empty;

        var (ok, error) = await _api.EliminarProductoAsync(prod.Id);
        if (!ok)
        {
            MensajeProducto = $"Error al eliminar: {error}";
            return;
        }

        await CargarProductosAsync();
        await ActualizarContadorStockBajoAsync();
        if (ProductoEditandoId == prod.Id)
            LimpiarFormProducto();
        MensajeProducto = $"Producto #{prod.Id} eliminado.";
    }

    private void LimpiarFormProducto()
    {
        ProductoEditandoId = null;
        TituloFormProducto = "Nuevo Producto";
        ProdCodigoBarras = string.Empty;
        ProdDescripcion = string.Empty;
        ProdStockMinimoTexto = "0";
        ProdUnidadMedida = "UN";
        ProdPrecioVentaTexto = string.Empty;
        ProdCategoriaSeleccionada = Categorias.FirstOrDefault();
    }

    // --- Comandos de Stock ---
    [RelayCommand]
    private async Task AbrirPanelStockAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        NotificarInteraccionGuia("ABRIR_STOCK");
        MensajeStock = string.Empty;
        StockCantidadTexto = string.Empty;
        StockMotivoTexto = string.Empty;
        StockTabIndex = 0;
        await CargarProductosAsync();
        StockProductoSeleccionado = Productos.FirstOrDefault();
        await CargarInventarioAbiertoAsync();
        _ = CargarLotesPorVencerAsync();
        _ = CargarStockBajoReposicionAsync();
        MostrarPanelStock = true;
    }

    [RelayCommand]
    private void CerrarPanelStock()
    {
        MostrarPanelStock = false;
    }

    private async Task CargarStockProductoAsync(ProductoDto? prod)
    {
        MovimientosStock.Clear();
        if (prod is null)
        {
            StockActualTexto = "Seleccioná un producto";
            return;
        }

        var stock = await _api.ObtenerStockAsync(sucursalId: 1, prod.Id);
        var minActual = stock?.StockMinimo ?? prod.StockMinimo;
        StockMinimoEditTexto = minActual.ToString("0.##", CultureInfo.InvariantCulture);
        StockActualTexto = stock is null
            ? $"Actual: 0  |  Mínimo: {minActual:0.###}"
            : $"Actual: {stock.Cantidad:0.###}  |  Mínimo: {minActual:0.###}";

        var movs = await _api.ObtenerMovimientosStockAsync(prod.Id);
        foreach (var m in movs)
            MovimientosStock.Add(m);
    }

    [RelayCommand]
    private async Task RegistrarMovimientoStockAsync()
    {
        MensajeStock = string.Empty;
        if (StockProductoSeleccionado is null)
        {
            MensajeStock = "Seleccioná un producto primero.";
            return;
        }

        if (!TryParseDecimal(StockCantidadTexto, out var cantidad) || cantidad == 0)
        {
            MensajeStock = "Ingresá una cantidad distinta de cero (usá negativo para restar si corresponde).";
            return;
        }

        var req = new RegistrarMovimientoStockRequest(
            SucursalId: 1,
            ProductoId: StockProductoSeleccionado.Id,
            UsuarioId: _api.UsuarioId,
            Tipo: StockTipoSeleccionado,
            Cantidad: cantidad,
            ReferenciaId: null,
            Motivo: string.IsNullOrWhiteSpace(StockMotivoTexto) ? null : StockMotivoTexto.Trim()
        );

        var (ok, id, error) = await _api.RegistrarMovimientoStockAsync(req);
        if (!ok)
        {
            MensajeStock = $"Error al registrar movimiento: {error}";
            return;
        }

        StockCantidadTexto = string.Empty;
        StockMotivoTexto = string.Empty;
        await CargarStockProductoAsync(StockProductoSeleccionado);
        MensajeStock = $"Movimiento #{id} registrado correctamente.";
    }

    // --- Comandos de Compras y Proveedores ---
    [RelayCommand]
    private async Task AbrirPanelComprasAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        MensajeCompras = string.Empty;
        MensajeProveedor = string.Empty;
        ItemsCompra.Clear();
        TotalCompra = 0;
        CompraNumeroComprobante = string.Empty;
        CompraCantidadTexto = "1";
        CompraCostoTexto = string.Empty;
        LimpiarFormProveedor();

        await CargarProductosAsync();
        await CargarProveedoresAsync();
        await CargarComprasRecientesAsync();

        CompraProveedorSeleccionado = Proveedores.FirstOrDefault();
        ProveedorCuentaSeleccionado = Proveedores.FirstOrDefault();
        CompraProductoSeleccionado = Productos.FirstOrDefault();
        await CargarCuentaProveedorAsync();
        MostrarPanelCompras = true;
    }

    [RelayCommand]
    private void CerrarPanelCompras()
    {
        MostrarPanelCompras = false;
    }

    private async Task CargarProveedoresAsync()
    {
        var lista = await _api.ObtenerProveedoresAsync();
        Proveedores.Clear();
        foreach (var p in lista)
            Proveedores.Add(p);
    }

    private async Task CargarComprasRecientesAsync()
    {
        var lista = await _api.ObtenerComprasRecientesAsync(50);
        ComprasRecientes.Clear();
        foreach (var c in lista)
            ComprasRecientes.Add(c);
    }

    [RelayCommand]
    private void AgregarItemCompra()
    {
        MensajeCompras = string.Empty;
        if (CompraProductoSeleccionado is null)
        {
            MensajeCompras = "Seleccioná un producto.";
            return;
        }

        if (!TryParseDecimal(CompraCantidadTexto, out var cant) || cant <= 0)
        {
            MensajeCompras = "Ingresá una cantidad mayor a cero.";
            return;
        }

        if (!TryParseDecimal(CompraCostoTexto, out var costo) || costo < 0)
        {
            MensajeCompras = "Ingresá un costo unitario válido (>= 0).";
            return;
        }

        decimal? nuevoPrecioVenta = null;
        if (!string.IsNullOrWhiteSpace(CompraNuevoPrecioVentaTexto))
        {
            if (!TryParseDecimal(CompraNuevoPrecioVentaTexto, out var npv) || npv <= 0m)
            {
                MensajeCompras = "El nuevo precio de venta debe ser mayor a cero (o dejalo vacío).";
                return;
            }
            nuevoPrecioVenta = npv;
        }

        ItemsCompra.Add(new CompraItemPos(
            CompraProductoSeleccionado.Id,
            CompraProductoSeleccionado.Descripcion,
            cant,
            costo,
            CompraProductoSeleccionado.PrecioVenta,
            nuevoPrecioVenta));

        TotalCompra = ItemsCompra.Sum(i => i.Subtotal);
        CompraCantidadTexto = "1";
        CompraCostoTexto = string.Empty;
        CompraNuevoPrecioVentaTexto = string.Empty;
    }

    [RelayCommand]
    private void QuitarItemCompra(CompraItemPos? item)
    {
        if (item is null) return;
        ItemsCompra.Remove(item);
        TotalCompra = ItemsCompra.Sum(i => i.Subtotal);
    }

    [RelayCommand]
    private async Task RegistrarCompraAsync()
    {
        MensajeCompras = string.Empty;
        if (CompraProveedorSeleccionado is null)
        {
            MensajeCompras = "Seleccioná un proveedor (creá uno en la pestaña Proveedores si no hay).";
            return;
        }

        if (ItemsCompra.Count == 0)
        {
            MensajeCompras = "Agregá al menos un producto a la compra.";
            return;
        }

        var req = new RegistrarCompraRequest(
            SucursalId: 1,
            ProveedorId: CompraProveedorSeleccionado.Id,
            UsuarioId: _api.UsuarioId,
            NumeroComprobante: string.IsNullOrWhiteSpace(CompraNumeroComprobante) ? null : CompraNumeroComprobante.Trim(),
            Observaciones: null,
            Items: ItemsCompra.Select(i => new CompraItemRequest(i.ProductoId, i.Cantidad, i.CostoUnitario, i.NuevoPrecioVenta)).ToList()
        );

        var (ok, data, error) = await _api.RegistrarCompraAsync(req);
        if (!ok || data is null)
        {
            MensajeCompras = $"Error al registrar compra: {error}";
            return;
        }

        ItemsCompra.Clear();
        TotalCompra = 0;
        CompraNumeroComprobante = string.Empty;
        CompraNuevoPrecioVentaTexto = string.Empty;
        await CargarComprasRecientesAsync();
        await CargarProductosAsync();

        var sufijoPrecios = data.PreciosActualizados > 0
            ? $" {data.PreciosActualizados} precio(s) de venta actualizados (disponibles en Etiquetas de hoy)."
            : string.Empty;
        var cantAlertas = data.AlertasMargen?.Count ?? 0;
        var sufijoAlerta = cantAlertas > 0
            ? $" ⚠ Atención: {cantAlertas} producto(s) quedaron con costo ≥ precio de venta."
            : string.Empty;

        MensajeCompras = $"Compra #{data.Id} registrada por ${data.Total:N2}. Stock y costos actualizados.{sufijoPrecios}{sufijoAlerta}";
        if (cantAlertas > 0)
            MostrarToast("Alerta de margen en compra", $"{cantAlertas} producto(s) quedaron vendiendo a pérdida. Revisá sus precios de venta.", ToastTipo.Advertencia);
        else if (data.PreciosActualizados > 0)
            MostrarToast("Precios actualizados", $"Se actualizaron {data.PreciosActualizados} precio(s). Ya están listos en Etiquetas modificadas hoy.", ToastTipo.Exito);
    }

    [RelayCommand]
    private void NuevoProveedor()
    {
        LimpiarFormProveedor();
        MensajeProveedor = string.Empty;
    }

    [RelayCommand]
    private void EditarProveedor(ProveedorDto? prov)
    {
        if (prov is null) return;
        ProveedorEditandoId = prov.Id;
        TituloFormProveedor = $"Editando Proveedor #{prov.Id}";
        ProvRazonSocial = prov.RazonSocial;
        ProvCuit = prov.Cuit ?? string.Empty;
        ProvTelefono = prov.Telefono ?? string.Empty;
        ProvEmail = prov.Email ?? string.Empty;
        MensajeProveedor = string.Empty;
    }

    [RelayCommand]
    private async Task GuardarProveedorAsync()
    {
        MensajeProveedor = string.Empty;
        if (string.IsNullOrWhiteSpace(ProvRazonSocial))
        {
            MensajeProveedor = "La razón social es obligatoria.";
            return;
        }

        if (ProveedorEditandoId is null)
        {
            var (ok, id, error) = await _api.CrearProveedorAsync(new CrearProveedorRequest(
                ProvRazonSocial.Trim(),
                string.IsNullOrWhiteSpace(ProvCuit) ? null : ProvCuit.Trim(),
                string.IsNullOrWhiteSpace(ProvTelefono) ? null : ProvTelefono.Trim(),
                string.IsNullOrWhiteSpace(ProvEmail) ? null : ProvEmail.Trim()));

            if (!ok)
            {
                MensajeProveedor = $"Error al crear proveedor: {error}";
                return;
            }

            await CargarProveedoresAsync();
            CompraProveedorSeleccionado ??= Proveedores.FirstOrDefault();
            LimpiarFormProveedor();
            MensajeProveedor = $"Proveedor #{id} creado correctamente.";
        }
        else
        {
            var id = ProveedorEditandoId.Value;
            var (ok, error) = await _api.ActualizarProveedorAsync(id, new ActualizarProveedorRequest(
                ProvRazonSocial.Trim(),
                string.IsNullOrWhiteSpace(ProvCuit) ? null : ProvCuit.Trim(),
                string.IsNullOrWhiteSpace(ProvTelefono) ? null : ProvTelefono.Trim(),
                string.IsNullOrWhiteSpace(ProvEmail) ? null : ProvEmail.Trim(),
                Activo: true));

            if (!ok)
            {
                MensajeProveedor = $"Error al actualizar proveedor: {error}";
                return;
            }

            await CargarProveedoresAsync();
            LimpiarFormProveedor();
            MensajeProveedor = $"Proveedor #{id} actualizado correctamente.";
        }
    }

    [RelayCommand]
    private async Task EliminarProveedorAsync(ProveedorDto? prov)
    {
        if (prov is null) return;
        MensajeProveedor = string.Empty;

        var (ok, error) = await _api.EliminarProveedorAsync(prov.Id);
        if (!ok)
        {
            MensajeProveedor = $"Error al eliminar proveedor: {error}";
            return;
        }

        await CargarProveedoresAsync();
        if (ProveedorEditandoId == prov.Id)
            LimpiarFormProveedor();
        MensajeProveedor = $"Proveedor #{prov.Id} eliminado.";
    }

    private void LimpiarFormProveedor()
    {
        ProveedorEditandoId = null;
        TituloFormProveedor = "Nuevo Proveedor";
        ProvRazonSocial = string.Empty;
        ProvCuit = string.Empty;
        ProvTelefono = string.Empty;
        ProvEmail = string.Empty;
    }

    // --- Comandos de Reportes ---
    [RelayCommand]
    private async Task AbrirPanelReportesAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        MensajeReportes = string.Empty;
        if (string.IsNullOrWhiteSpace(FechaReporteTexto))
            FechaReporteTexto = DateTime.Now.ToString("yyyy-MM-dd");

        await CargarReportesAsync();
        await CargarGastosYResultadoNetoAsync();
        MostrarPanelReportes = true;
    }

    [RelayCommand]
    private void CerrarPanelReportes()
    {
        MostrarPanelReportes = false;
    }

    [RelayCommand]
    private async Task CargarReportesAsync()
    {
        MensajeReportes = string.Empty;
        var resumen = await _api.ObtenerResumenDiarioAsync(FechaReporteTexto);
        if (resumen is null)
        {
            MensajeReportes = "No se pudo obtener el resumen diario (verificá el formato YYYY-MM-DD).";
        }
        else
        {
            ResumenDiario = resumen;
        }

        await CargarStockBajoReposicionAsync();
    }

    [RelayCommand]
    private void ExportarReportesCsv()
    {
        try
        {
            var carpeta = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SupermercadoERP",
                "reportes");
            Directory.CreateDirectory(carpeta);

            var fecha = string.IsNullOrWhiteSpace(FechaReporteTexto)
                ? DateTime.Now.ToString("yyyy-MM-dd")
                : FechaReporteTexto.Trim();

            var archivoVentas = Path.Combine(carpeta, $"ventas_{fecha}.csv");
            var sbVentas = new StringBuilder();
            sbVentas.AppendLine("Fecha,CantidadVentas,CantidadAnuladas,TotalVendido");
            if (ResumenDiario is not null)
            {
                var totalVendido = ResumenDiario.TotalVendido.ToString("0.00", CultureInfo.InvariantCulture);
                sbVentas.AppendLine($"{ResumenDiario.Fecha:yyyy-MM-dd},{ResumenDiario.CantidadVentas},{ResumenDiario.CantidadAnuladas},{totalVendido}");
                sbVentas.AppendLine();
                sbVentas.AppendLine("MedioPago,CantidadPagos,Total");
                foreach (var m in ResumenDiario.PorMedioPago)
                {
                    var totalMedio = m.Total.ToString("0.00", CultureInfo.InvariantCulture);
                    var medioEsc = m.MedioPago.Replace("\"", "\"\"");
                    sbVentas.AppendLine($"\"{medioEsc}\",{m.CantidadPagos},{totalMedio}");
                }
            }
            File.WriteAllText(archivoVentas, sbVentas.ToString(), Encoding.UTF8);

            var archivoStock = Path.Combine(carpeta, $"stock_bajo_{fecha}.csv");
            var sbStock = new StringBuilder();
            sbStock.AppendLine("ProductoId,CodigoBarras,Descripcion,CantidadActual,StockMinimo");
            foreach (var s in StockBajo)
            {
                var desc = (s.Descripcion ?? string.Empty).Replace("\"", "\"\"");
                var cod = (s.CodigoBarras ?? string.Empty).Replace("\"", "\"\"");
                var actual = s.CantidadActual.ToString("0.###", CultureInfo.InvariantCulture);
                var minimo = s.StockMinimo.ToString("0.###", CultureInfo.InvariantCulture);
                sbStock.AppendLine($"{s.ProductoId},\"{cod}\",\"{desc}\",{actual},{minimo}");
            }
            File.WriteAllText(archivoStock, sbStock.ToString(), Encoding.UTF8);

            MensajeReportes = $"CSV exportados en: {carpeta}";
        }
        catch (Exception ex)
        {
            MensajeReportes = $"Error al exportar CSV: {ex.Message}";
        }
    }

    // --- Comandos de Historial de Ventas ---
    [RelayCommand]
    private async Task AbrirPanelVentasAsync()
    {
        LimpiarMensaje();
        CerrarTodosLosModales();
        NotificarInteraccionGuia("ABRIR_VENTAS");
        MensajeVentas = string.Empty;
        VentaSeleccionadaDetalle = null;
        await CargarVentasRecientesAsync();
        if (PuedeGestionOperativa)
            await CargarContracargosPendientesAsync();
        MostrarPanelVentas = true;
    }

    [RelayCommand]
    private void CerrarPanelVentas()
    {
        MostrarPanelVentas = false;
    }

    private async Task CargarVentasRecientesAsync()
    {
        await BuscarVentasFiltradasAsync(resetPagina: false);
    }

    [RelayCommand]
    private async Task VerDetalleVentaAsync(VentaResumenDto? venta)
    {
        if (venta is null) return;
        MensajeVentas = string.Empty;
        MotivoAnulacionTexto = string.Empty;
        VentaSeleccionadaDetalle = await _api.ObtenerVentaPorIdAsync(venta.Id);
        await CargarDevolucionesDeVentaAsync(VentaSeleccionadaDetalle);
    }

    [RelayCommand]
    private async Task AnularVentaAsync(VentaResumenDto? venta)
    {
        if (venta is null) return;
        MensajeVentas = string.Empty;
        VentaSeleccionadaDetalle = await _api.ObtenerVentaPorIdAsync(venta.Id);
        await CargarDevolucionesDeVentaAsync(VentaSeleccionadaDetalle);

        if (VentaSeleccionadaDetalle is null)
            return;

        if (VentaSeleccionadaDetalle.Estado != "COMPLETADA")
        {
            MensajeVentas = $"La venta #{venta.Id} ya está en estado {VentaSeleccionadaDetalle.Estado}.";
            return;
        }

        MensajeVentas = $"Ingresá el motivo de anulación de la venta #{venta.Id} en el panel derecho y presioná \"Confirmar Anulación\".";
    }

    // --- Comandos de POS ---
    [RelayCommand]
    private async Task AgregarProductoAsync()
    {
        if (!ValidarPosEditable()) return;
        NotificarInteraccionGuia("ENFOCAR_BUSCADOR");
        LimpiarMensaje();
        var texto = CodigoBarrasInput.Trim();
        if (string.IsNullOrWhiteSpace(texto))
            return;

        var escaneo = BalanzaParser.Parsear(texto);
        var prod = await _api.BuscarProductoPorCodigoAsync(escaneo.CodigoBusqueda);

        if (prod is null && !string.IsNullOrWhiteSpace(escaneo.CodigoAlternativo))
        {
            prod = await _api.BuscarProductoPorCodigoAsync(escaneo.CodigoAlternativo);
        }

        if (prod is null && escaneo.EsEtiquetaBalanza)
        {
            // Fallback por si el código completo EAN-13 está cargado tal cual
            prod = await _api.BuscarProductoPorCodigoAsync(texto);
        }

        decimal multiplicadorBulto = 1m;
        if (prod is null)
        {
            var bulto = await _api.BuscarBultoPorCodigoAsync(escaneo.CodigoBusqueda);
            if (bulto is not null)
            {
                prod = Productos.FirstOrDefault(p => p.Id == bulto.ProductoId);
                if (prod is not null)
                {
                    multiplicadorBulto = bulto.UnidadesPorBulto;
                    MostrarOk($"Bulto detectado: {bulto.NombreBulto} (x{bulto.UnidadesPorBulto:0.###} u.)");
                }
            }
        }

        if (prod is null)
        {
            if (SugerenciasPos.Count == 1)
            {
                prod = SugerenciasPos[0];
            }
            else
            {
                MostrarError($"No se encontró producto exacto para '{texto}'. Seleccionalo de las sugerencias.");
                return;
            }
        }

        decimal cantidad = 1m;
        if (escaneo.CantidadOverride.HasValue && escaneo.CantidadOverride.Value > 0)
        {
            cantidad = escaneo.CantidadOverride.Value;
        }
        else if (escaneo.ImporteOverride.HasValue && escaneo.ImporteOverride.Value > 0 && prod.PrecioVenta > 0)
        {
            cantidad = Math.Round(escaneo.ImporteOverride.Value / prod.PrecioVenta, 3, MidpointRounding.AwayFromZero);
            if (cantidad <= 0) cantidad = 0.001m;
        }

        AgregarProductoAlCarrito(prod, cantidad * multiplicadorBulto);
    }

    [RelayCommand]
    private void SeleccionarSugerenciaPos(ProductoDto? prod)
    {
        if (!ValidarPosEditable()) return;
        if (prod is null) return;
        LimpiarMensaje();
        AgregarProductoAlCarrito(prod, 1m);
    }

    private void AgregarProductoAlCarrito(ProductoDto prod, decimal cantidad = 1m)
    {
        if (!ValidarPosEditable()) return;
        var existente = Carrito.FirstOrDefault(i => i.ProductoId == prod.Id);
        if (existente is not null)
        {
            existente.Cantidad += cantidad;
            RecalcularTotal();
        }
        else
        {
            Carrito.Add(new CartItemViewModel
            {
                ProductoId = prod.Id,
                Descripcion = prod.Descripcion,
                PrecioUnitario = CalcularPrecioConLista(prod.PrecioVenta),
                CostoUnitario = prod.PrecioCosto,
                IvaPorcentaje = prod.IvaPorcentaje,
                Cantidad = cantidad
            });
        }

        CodigoBarrasInput = string.Empty;
        SugerenciasPos.Clear();
        MostrarSugerenciasPos = false;
    }

    [RelayCommand]
    private void SumarCantidad(CartItemViewModel? item)
    {
        if (!ValidarPosEditable()) return;
        if (item is null) return;
        item.Cantidad += 1;
        RecalcularTotal();
    }

    [RelayCommand]
    private void RestarCantidad(CartItemViewModel? item)
    {
        if (!ValidarPosEditable()) return;
        if (item is null) return;
        if (item.Cantidad > 1)
        {
            item.Cantidad -= 1;
            RecalcularTotal();
        }
        else
        {
            SolicitarAutorizacionSupervisor(
                $"Quitar '{item.Descripcion}' del carrito",
                () =>
                {
                    Carrito.Remove(item);
                    RecalcularTotal();
                    return Task.CompletedTask;
                });
        }
    }

    [RelayCommand]
    private void QuitarItem(CartItemViewModel? item)
    {
        if (!ValidarPosEditable()) return;
        if (item is null) return;
        Carrito.Remove(item);
        RecalcularTotal();
        _ = _api.RegistrarAuditoriaSilenciosaAsync(
            "QUITAR_ITEM_CARRITO",
            "POS_CARRITO",
            item.ProductoId.ToString(),
            $"Quitó '{item.Descripcion}' x{item.Cantidad:0.###} (${item.ImporteBruto:N2}) sin PIN",
            _terminal.Nombre);
    }

    [RelayCommand]
    private void AgregarPagoParcial()
    {
        if (!ValidarPosEditable()) return;
        LimpiarMensaje();
        if (TotalVenta <= 0)
        {
            MostrarError("Agregá productos antes de cargar pagos.");
            return;
        }

        decimal monto;
        if (string.IsNullOrWhiteSpace(MontoPagoTexto))
        {
            monto = RestantePorPagar;
        }
        else if (!TryParseDecimal(MontoPagoTexto, out monto) || monto <= 0)
        {
            MostrarError("Ingresá un monto de pago válido (> 0).");
            return;
        }

        if (monto <= 0)
        {
            MostrarError("El total de la venta ya está cubierto.");
            return;
        }

        var esEfectivoNuevo = EsMedioPagoEfectivo(MedioPagoSeleccionado.Nombre);
        var totalNoEfectivoActual = PagosCombinados
            .Where(p => !EsMedioPagoEfectivo(p.MedioPagoNombre))
            .Sum(p => p.Monto);

        if (!esEfectivoNuevo && (totalNoEfectivoActual + monto) > TotalVenta)
        {
            MostrarError(
                $"Los pagos que no son en efectivo no pueden superar el total (${TotalVenta:N2}). Máximo permitido en {MedioPagoSeleccionado.Nombre}: ${Math.Max(0m, TotalVenta - totalNoEfectivoActual):N2}.");
            return;
        }

        if (esEfectivoNuevo && totalNoEfectivoActual >= TotalVenta)
        {
            MostrarError("El total ya está cubierto por otros medios de pago.");
            return;
        }

        PagosCombinados.Add(new PagoPosItem(
            MedioPagoSeleccionado.Id,
            MedioPagoSeleccionado.Nombre,
            monto,
            TarjetaPosSeleccionada?.Id,
            TarjetaPosSeleccionada?.Nombre));
        MontoPagoTexto = string.Empty;
    }

    [RelayCommand]
    private void QuitarPagoParcial(PagoPosItem? pago)
    {
        if (!ValidarPosEditable()) return;
        if (pago is not null)
            PagosCombinados.Remove(pago);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PuedeEditarPos))]
    private bool _estaCobrando;

    [RelayCommand]
    private async Task CobrarAsync()
    {
        if (EstaCobrando) return;
        LimpiarMensaje();
        if (Carrito.Count == 0)
        {
            MostrarError("Agregá al menos un producto antes de cobrar.");
            return;
        }

        if (!HayCajaAbierta)
        {
            MostrarError("No hay una caja abierta. Abrí la caja antes de cobrar.");
            return;
        }

        if (CajaPerteneceAOtroUsuario)
        {
            MostrarError($"No podés cobrar: {_terminal.Nombre} tiene un turno abierto por otro cajero (usuario #{CajaActual!.UsuarioId}). Debe cerrarlo primero.");
            return;
        }

        if (!TryParseDecimal(DescuentoTexto, out var descuentoInput) || descuentoInput < 0)
        {
            MostrarError("El descuento debe ser un número mayor o igual a 0.");
            return;
        }

        if (TipoDescuentoSeleccionado == "%" && descuentoInput > 100m)
        {
            MostrarError("El descuento porcentual no puede superar el 100%.");
            return;
        }

        if (TipoDescuentoSeleccionado == "%" && descuentoInput > 100m)
        {
            MostrarError("El descuento porcentual no puede superar el 100%.");
            return;
        }

        const decimal topeDescuentoPorcentajeCajero = 10m;
        var esCajero = !EsAdmin && !EsSupervisor;
        var subtotalCarrito = Carrito.Sum(i => i.ImporteBruto - Math.Max(0m, i.Descuento));
        var descuentoGeneralEfectivo = TipoDescuentoSeleccionado == "%"
            ? subtotalCarrito * (descuentoInput / 100m)
            : descuentoInput;
        var porcentajeEfectivo = subtotalCarrito > 0m
            ? (descuentoGeneralEfectivo / subtotalCarrito) * 100m
            : 0m;

        var superaTopeItem = Carrito.Any(i =>
        {
            if (i.ImporteBruto <= 0m) return false;
            var d = Math.Max(0m, i.Descuento);
            return (d / i.ImporteBruto) * 100m > topeDescuentoPorcentajeCajero;
        });

        if (esCajero && (porcentajeEfectivo > topeDescuentoPorcentajeCajero || superaTopeItem))
        {
            SolicitarAutorizacionSupervisor(
                $"Descuento superior al {topeDescuentoPorcentajeCajero:0.#}% en venta (efectivo {porcentajeEfectivo:0.#}%)",
                async () => await EjecutarCobroApiAsync(descuentoInput));
            return;
        }

        await EjecutarCobroApiAsync(descuentoInput);
    }

    private async Task EjecutarCobroApiAsync(decimal descuentoInput)
    {
        if (EstaCobrando) return;
        EstaCobrando = true;
        try
        {
            await EjecutarCobroApiCoreAsync(descuentoInput);
        }
        catch (Exception ex)
        {
            MostrarError($"Error de conexión al registrar la venta: {ex.Message}");
        }
        finally
        {
            EstaCobrando = false;
        }
    }

    private async Task EjecutarCobroApiCoreAsync(decimal descuentoInput)
    {
        var items = new List<VentaItemRequest>();
        foreach (var i in Carrito)
        {
            if (!i.TieneDescuentoValido(out var descItem))
            {
                MostrarError($"Descuento inválido en '{i.Descripcion}' (debe ser entre $0 y ${i.ImporteBruto:N2}).");
                return;
            }
            items.Add(new VentaItemRequest(
                i.ProductoId,
                i.Cantidad,
                i.PrecioUnitario,
                i.CostoUnitario,
                i.IvaPorcentaje,
                descItem
            ));
        }

        var subtotal = items.Sum(i => (i.Cantidad * i.PrecioUnitario) - i.Descuento);
        var descuento = TipoDescuentoSeleccionado == "%"
            ? Math.Round(subtotal * (descuentoInput / 100m), 2, MidpointRounding.AwayFromZero)
            : descuentoInput;

        if (descuento > subtotal)
        {
            MostrarError("El descuento no puede superar el subtotal.");
            return;
        }

        var total = subtotal - descuento;
        List<VentaPagoRequest> pagos;
        string resumenMedio;

        if (PagosCombinados.Count > 0)
        {
            var (pagosOk, _, pagosErr) = PosCalculationService.ValidarPagos(
                total,
                PagosCombinados.Select(p => (EsMedioPagoEfectivo(p.MedioPagoNombre), p.Monto)));
            if (!pagosOk)
            {
                MostrarError(pagosErr!);
                return;
            }

            pagos = PagosCombinados
                .Select(p => new VentaPagoRequest(p.MedioPagoId, p.Monto, null, p.TarjetaId))
                .ToList();
            resumenMedio = string.Join(" + ", PagosCombinados.Select(p => p.EtiquetaDisplay).Distinct());
        }
        else
        {
            var montoPagoUnico = total;
            if (EsEfectivo && TryParseDecimal(MontoRecibidoTexto, out var recibido) && recibido > total)
                montoPagoUnico = Math.Round(recibido, 2, MidpointRounding.AwayFromZero);

            pagos = new() { new VentaPagoRequest(MedioPagoSeleccionado.Id, montoPagoUnico, null, TarjetaPosSeleccionada?.Id) };
            resumenMedio = TarjetaPosSeleccionada is not null
                ? $"{MedioPagoSeleccionado.Nombre} ({TarjetaPosSeleccionada.Nombre})"
                : MedioPagoSeleccionado.Nombre;
        }

        var montoFiadoPos = pagos.Where(p => p.MedioPagoId == 6).Sum(p => p.Monto);
        if (montoFiadoPos > 0m && ClientePosSeleccionado is null)
        {
            MostrarError("Seleccioná un cliente para registrar un pago en Cuenta Corriente.");
            return;
        }

        // Si el terminal ya está en Modo Offline (sin conexión), registrar atómicamente en SQLite local
        if (SinConexionServidor && !HayCobroPendienteReintento)
        {
            await IntentarRegistrarVentaOfflineAsync(items, subtotal, descuento, total, pagos, resumenMedio);
            return;
        }

        _ventaIdempotencyKey ??= Guid.NewGuid();
        var request = new RegistrarVentaRequest(
            SucursalId: _terminal.SucursalId,
            CajaId: CajaActual!.Id,
            UsuarioId: _api.UsuarioId,
            IdempotencyKey: _ventaIdempotencyKey.Value,
            Descuento: descuento,
            Items: items,
            Pagos: pagos,
            ClienteId: montoFiadoPos > 0m ? ClientePosSeleccionado!.Id : null,
            ListaPrecioId: ListaPrecioPosSeleccionada is { Id: > 0 } ? ListaPrecioPosSeleccionada.Id : null
        );

        // Persistir clave de idempotencia y pagos ANTES de enviar (marcando cobro pendiente en disco
        // por si la app se cierra/corta la luz a mitad del envío, para que al reiniciar arranque bloqueado)
        GuardarEstadoPosLocal(forzarCobroPendiente: true);

        var (ok, data, error, esErrorRed) = await _api.RegistrarVentaConEstadoRedAsync(request);
        if (!ok || data is null)
        {
            if (esErrorRed)
            {
                HayCobroPendienteReintento = true;
                MensajeCobroPendiente =
                    "Se perdió la conexión durante el cobro. El carrito, descuentos, cliente y pagos quedan bloqueados con su clave única para evitar duplicados. Reintentá cuando vuelva la conexión o verificá en el servidor antes de liberar.";
                GuardarEstadoPosLocal();
                MostrarError($"Sin conexión al registrar la venta: {error}. Tu venta está bloqueada y protegida para reintentar sin duplicarse.");
            }
            else
            {
                if (!HayCobroPendienteReintento)
                {
                    // El servidor rechazó explícitamente la venta (error de validación/negocio): liberar clave solo si no venía de un reintento pendiente
                    _ventaIdempotencyKey = null;
                    GuardarEstadoPosLocal();
                }
                MostrarError($"Error al registrar venta: {error}");
            }
            return;
        }

        var vueltoCobrado = Vuelto;
        _ventaIdempotencyKey = null;
        HayCobroPendienteReintento = false;
        MensajeCobroPendiente = string.Empty;
        UltimaVentaId = data.Id;
        MpOrdenActualRef = string.Empty;
        MpEstadoPosTexto = string.Empty;
        Carrito.Clear();
        PagosCombinados.Clear();
        DescuentoTexto = "0";
        MontoPagoTexto = string.Empty;
        MontoRecibidoTexto = string.Empty;
        ClientePosSeleccionado = null;
        GuardarEstadoPosLocal();
        _visorClienteVm.MostrarGraciasPorCompra(data.Total, vueltoCobrado);
        if (EsAdmin || EsSupervisor) _ = ActualizarContadorStockBajoAsync();

        string sufijoFiscal = string.Empty;
        if (FacturarAutomaticoAlCobrar)
        {
            var (okFact, factData, msgFact) = await _api.EmitirFacturaVentaAsync(data.Id);
            sufijoFiscal = okFact && factData is not null
                ? $" · Fact. {factData.Letra} {factData.PuntoVenta:D4}-{factData.NumeroComprobante:D8} (CAE {factData.Cae})"
                : $" · ARCA: {msgFact}";
        }

        if (ImprimirTicketAlCobrar)
        {
            var (okImp, msgImp) = await ImprimirVentaAutomaticaAsync(data.Id);
            MostrarOk(okImp
                ? $"Venta #{data.Id} registrada por ${data.Total:N2} ({resumenMedio}){sufijoFiscal} · Ticket enviado."
                : $"Venta #{data.Id} registrada por ${data.Total:N2} ({resumenMedio}){sufijoFiscal} · Aviso impresora: {msgImp}");
        }
        else
        {
            MostrarOk($"Venta #{data.Id} registrada por ${data.Total:N2} ({resumenMedio}){sufijoFiscal}.");
        }
    }

    [RelayCommand]
    private async Task ImprimirUltimoTicketAsync()
    {
        if (UltimaVentaId is null) return;
        LimpiarMensaje();
        var detalle = await _api.ObtenerVentaPorIdAsync(UltimaVentaId.Value);
        if (detalle is null)
        {
            MostrarError($"No se pudo cargar la venta #{UltimaVentaId} para imprimir.");
            return;
        }

        try
        {
            TicketService.GenerarYAbrirTicket(detalle);
            MostrarOk($"Ticket de venta #{detalle.Id} abierto para impresión.");
        }
        catch (Exception ex)
        {
            MostrarError($"Error al abrir ticket: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ImprimirTicketSeleccionado()
    {
        if (VentaSeleccionadaDetalle is null) return;
        MensajeVentas = string.Empty;
        try
        {
            TicketService.GenerarYAbrirTicket(VentaSeleccionadaDetalle);
            MensajeVentas = $"Ticket de venta #{VentaSeleccionadaDetalle.Id} abierto para impresión.";
        }
        catch (Exception ex)
        {
            MensajeVentas = $"Error al abrir ticket: {ex.Message}";
        }
    }

    private void RecalcularTotal()
    {
        AplicarPromocionesAlCarrito();
        SubtotalVenta = Carrito.Sum(i => i.Subtotal);
        var raw = TryParseDecimal(DescuentoTexto, out var d) && d > 0 ? d : 0m;
        var calc = TipoDescuentoSeleccionado == "%"
            ? Math.Round(SubtotalVenta * (Math.Min(raw, 100m) / 100m), 2, MidpointRounding.AwayFromZero)
            : raw;
        DescuentoAplicadoMonto = Math.Min(calc, SubtotalVenta);
        TotalVenta = Math.Max(0, SubtotalVenta - DescuentoAplicadoMonto);
        OnPropertyChanged(nameof(Vuelto));
        OnPropertyChanged(nameof(RestantePorPagar));
        OnPropertyChanged(nameof(MostrarDescuentoPorcentaje));
        ActualizarVisorCliente();
    }

    private static bool TryParseDecimal(string? texto, out decimal valor)
    {
        valor = 0m;
        var s = (texto ?? string.Empty).Trim().Replace("$", "").Replace(" ", "");
        if (string.IsNullOrEmpty(s)) return false;

        var lastDot = s.LastIndexOf('.');
        var lastComma = s.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            // El separador más a la derecha es el decimal; el otro es separador de miles
            if (lastComma > lastDot)
                s = s.Replace(".", "").Replace(',', '.');
            else
                s = s.Replace(",", "");
        }
        else if (lastComma >= 0)
        {
            s = s.Count(c => c == ',') > 1
                ? s.Replace(",", "")
                : s.Replace(',', '.');
        }
        else if (lastDot >= 0 && s.Count(c => c == '.') > 1)
        {
            s = s.Replace(".", "");
        }

        return decimal.TryParse(
            s,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out valor);
    }

    private void MostrarError(string msg)
    {
        EsError = true;
        MensajeEstado = msg;
    }

    private void MostrarOk(string msg)
    {
        EsError = false;
        MensajeEstado = msg;
    }

    private void LimpiarMensaje()
    {
        MensajeEstado = string.Empty;
        EsError = false;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarLogin))]
    private bool _requiereSetup;

    [ObservableProperty]
    private string _setupUsername = "admin";

    [ObservableProperty]
    private string _setupPassword = string.Empty;

    [ObservableProperty]
    private string _setupConfirmarPassword = string.Empty;

    public bool MostrarLogin => !EstaAutenticado && !RequiereSetup && !RequiereCambioPassword;

    partial void OnEstaAutenticadoChanged(bool value) => OnPropertyChanged(nameof(MostrarLogin));

    private async Task VerificarSetupInicialAsync()
    {
        RequiereSetup = await _api.RequiereSetupAsync();
    }

    [RelayCommand]
    private async Task CompletarSetupInicialAsync()
    {
        if (string.IsNullOrWhiteSpace(SetupUsername))
        {
            MensajeEstado = "Ingresá un nombre de usuario.";
            return;
        }
        var (pwdValida, pwdError) = PasswordPolicyHelper.Validar(SetupPassword);
        if (!pwdValida)
        {
            MensajeEstado = pwdError!;
            return;
        }
        if (SetupPassword != SetupConfirmarPassword)
        {
            MensajeEstado = "Las contraseñas no coinciden.";
            return;
        }

        var (ok, msg) = await _api.SetupInicialAsync(SetupUsername.Trim(), SetupPassword);
        if (!ok)
        {
            MensajeEstado = msg;
            return;
        }

        Username = SetupUsername.Trim();
        Password = string.Empty;
        SetupPassword = string.Empty;
        SetupConfirmarPassword = string.Empty;
        RequiereSetup = false;
        MensajeEstado = "Administrador creado. Ingresá con tu nueva contraseña.";
    }
}
