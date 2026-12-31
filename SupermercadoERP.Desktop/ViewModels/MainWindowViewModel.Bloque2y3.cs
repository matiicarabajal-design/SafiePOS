using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Desktop.Views;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    // ========================================================================
    // 1. TOMA DE INVENTARIO FÍSICO (Bloque 2)
    // ========================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HayInventarioAbierto))]
    [NotifyPropertyChangedFor(nameof(ResumenInventarioAbiertoTexto))]
    private InventarioFisicoDto? _inventarioAbierto;

    public bool HayInventarioAbierto => InventarioAbierto is not null;

    public string ResumenInventarioAbiertoTexto => InventarioAbierto is null
        ? "Sin conteo físico abierto."
        : $"Inventario #{InventarioAbierto.Id} abierto · {InventarioAbierto.Items.Count} producto(s) contados · Dif. valorizada: ${InventarioAbierto.TotalDiferenciaValor:N2}";

    public ObservableCollection<InventarioFisicoItemDto> InventarioItems { get; } = new();
    [ObservableProperty] private string _invObservacionesTexto = string.Empty;
    [ObservableProperty] private string _invCodigoBarrasInput = string.Empty;
    [ObservableProperty] private string _invCantidadContadaTexto = "1";
    [ObservableProperty] private bool _invSumarCantidad = true;
    [ObservableProperty] private string _mensajeInventario = string.Empty;

    [RelayCommand]
    private async Task CargarInventarioAbiertoAsync()
    {
        var inv = await _api.ObtenerInventarioAbiertoAsync(_terminal.SucursalId);
        ActualizarVistaInventario(inv);
    }

    private void ActualizarVistaInventario(InventarioFisicoDto? inv)
    {
        InventarioAbierto = inv;
        InventarioItems.Clear();
        if (inv?.Items is not null)
        {
            foreach (var it in inv.Items)
                InventarioItems.Add(it);
        }
        OnPropertyChanged(nameof(HayInventarioAbierto));
        OnPropertyChanged(nameof(ResumenInventarioAbiertoTexto));
    }

    [RelayCommand]
    private async Task AbrirInventarioFisicoAsync()
    {
        MensajeInventario = string.Empty;
        var (ok, data, err) = await _api.AbrirInventarioAsync(_terminal.SucursalId, InvObservacionesTexto);
        if (!ok || data is null)
        {
            MensajeInventario = $"Error: {err}";
            return;
        }
        ActualizarVistaInventario(data);
        MensajeInventario = $"Inventario #{data.Id} abierto. Escaneá productos y cargá cantidades contadas.";
    }

    [RelayCommand]
    private async Task RegistrarConteoInventarioAsync()
    {
        if (InventarioAbierto is null)
        {
            MensajeInventario = "Abrí un inventario físico primero.";
            return;
        }
        if (string.IsNullOrWhiteSpace(InvCodigoBarrasInput))
        {
            MensajeInventario = "Escaneá o escribí el código de barras del producto.";
            return;
        }
        if (!TryParseDecimal(InvCantidadContadaTexto, out var cant) || cant < 0m)
        {
            MensajeInventario = "Ingresá una cantidad válida (>= 0).";
            return;
        }

        var (ok, data, err) = await _api.RegistrarConteoInventarioAsync(
            InventarioAbierto.Id, null, InvCodigoBarrasInput.Trim(), cant, InvSumarCantidad);
        if (!ok || data is null)
        {
            MensajeInventario = $"Error: {err}";
            return;
        }
        ActualizarVistaInventario(data);
        InvCodigoBarrasInput = string.Empty;
        InvCantidadContadaTexto = "1";
        MensajeInventario = "Conteo registrado.";
    }

    [RelayCommand]
    private async Task AplicarInventarioFisicoAsync()
    {
        if (InventarioAbierto is null) return;
        var (ok, res, err) = await _api.AplicarInventarioAsync(InventarioAbierto.Id);
        if (!ok || res is null)
        {
            MensajeInventario = $"Error al aplicar inventario: {err}";
            return;
        }

        ActualizarVistaInventario(null);
        MensajeInventario = res.Mensaje;
        MostrarToast("Inventario aplicado", res.Mensaje, ToastTipo.Exito);
    }

    [RelayCommand]
    private async Task CancelarInventarioFisicoAsync()
    {
        if (InventarioAbierto is null) return;
        var (ok, err) = await _api.CancelarInventarioAsync(InventarioAbierto.Id);
        if (!ok)
        {
            MensajeInventario = $"No se pudo cancelar: {err}";
            return;
        }
        ActualizarVistaInventario(null);
        MensajeInventario = "Inventario físico cancelado sin modificar stock.";
    }

    // ========================================================================
    // 2. CUENTA CORRIENTE DE PROVEEDORES Y VENCIMIENTOS (Bloque 2)
    // ========================================================================
    [ObservableProperty] private ProveedorDto? _proveedorCuentaSeleccionado;
    [ObservableProperty] private string _saldoProveedorActualTexto = "$0,00";
    public ObservableCollection<MovimientoProveedorDto> MovimientosProveedor { get; } = new();
    public ObservableCollection<CompraVencimientoDto> VencimientosProveedores { get; } = new();
    public ObservableCollection<string> MediosPagoProveedor { get; } = new() { "TRANSFERENCIA", "EFECTIVO", "CHEQUE", "DEBITO" };

    [ObservableProperty] private string _pagoProvMontoTexto = string.Empty;
    [ObservableProperty] private string _pagoProvMedioSeleccionado = "TRANSFERENCIA";
    [ObservableProperty] private string _pagoProvComprobanteTexto = string.Empty;
    [ObservableProperty] private string _pagoProvObsTexto = string.Empty;
    [ObservableProperty] private string _mensajeCuentaProveedor = string.Empty;

    partial void OnProveedorCuentaSeleccionadoChanged(ProveedorDto? value)
    {
        if (value is not null)
            _ = CargarCuentaProveedorAsync();
    }

    [RelayCommand]
    private async Task CargarCuentaProveedorAsync()
    {
        await CargarVencimientosProveedoresAsync();
        if (ProveedorCuentaSeleccionado is null)
        {
            SaldoProveedorActualTexto = "$0,00";
            MovimientosProveedor.Clear();
            return;
        }

        var cuenta = await _api.ObtenerCuentaProveedorAsync(ProveedorCuentaSeleccionado.Id);
        MovimientosProveedor.Clear();
        if (cuenta is null)
        {
            SaldoProveedorActualTexto = "$0,00";
            return;
        }

        SaldoProveedorActualTexto = $"${cuenta.SaldoActual:N2}";
        foreach (var m in cuenta.Movimientos)
            MovimientosProveedor.Add(m);
    }

    [RelayCommand]
    private async Task CargarVencimientosProveedoresAsync()
    {
        var lista = await _api.ObtenerVencimientosProveedoresAsync();
        VencimientosProveedores.Clear();
        foreach (var v in lista)
            VencimientosProveedores.Add(v);
    }

    [RelayCommand]
    private async Task RegistrarPagoProveedorAsync()
    {
        MensajeCuentaProveedor = string.Empty;
        if (ProveedorCuentaSeleccionado is null)
        {
            MensajeCuentaProveedor = "Seleccioná un proveedor.";
            return;
        }
        if (!TryParseDecimal(PagoProvMontoTexto, out var monto) || monto <= 0m)
        {
            MensajeCuentaProveedor = "Ingresá un monto de pago mayor a 0.";
            return;
        }

        var (ok, msg) = await _api.RegistrarPagoProveedorAsync(
            ProveedorCuentaSeleccionado.Id, monto, PagoProvMedioSeleccionado, PagoProvComprobanteTexto, PagoProvObsTexto);
        MensajeCuentaProveedor = msg;
        if (ok)
        {
            PagoProvMontoTexto = string.Empty;
            PagoProvComprobanteTexto = string.Empty;
            PagoProvObsTexto = string.Empty;
            await CargarCuentaProveedorAsync();
            MostrarToast("Pago registrado", msg, ToastTipo.Exito);
        }
    }

    // ========================================================================
    // 3. MÚLTIPLES CÓDIGOS DE BARRAS (EAN ALTERNATIVOS) (Bloque 2)
    // ========================================================================
    [ObservableProperty] private ProductoDto? _productoEanAltSeleccionado;
    public ObservableCollection<CodigoAlternativoDto> CodigosAlternativosProducto { get; } = new();
    [ObservableProperty] private string _nuevoEanAltTexto = string.Empty;
    [ObservableProperty] private string _nuevoEanAltDescTexto = string.Empty;
    [ObservableProperty] private string _mensajeEanAlt = string.Empty;

    partial void OnProductoEanAltSeleccionadoChanged(ProductoDto? value)
    {
        if (value is not null)
            _ = CargarCodigosAlternativosAsync();
    }

    [RelayCommand]
    private async Task CargarCodigosAlternativosAsync()
    {
        CodigosAlternativosProducto.Clear();
        if (ProductoEanAltSeleccionado is null) return;
        var lista = await _api.ListarCodigosAlternativosAsync(ProductoEanAltSeleccionado.Id);
        foreach (var c in lista)
            CodigosAlternativosProducto.Add(c);
    }

    [RelayCommand]
    private async Task AgregarCodigoAlternativoAsync()
    {
        MensajeEanAlt = string.Empty;
        if (ProductoEanAltSeleccionado is null)
        {
            MensajeEanAlt = "Seleccioná un producto primero.";
            return;
        }
        if (string.IsNullOrWhiteSpace(NuevoEanAltTexto))
        {
            MensajeEanAlt = "Ingresá o escaneá el código de barras alternativo.";
            return;
        }

        var (ok, msg) = await _api.AgregarCodigoAlternativoAsync(
            ProductoEanAltSeleccionado.Id, NuevoEanAltTexto.Trim(), NuevoEanAltDescTexto);
        MensajeEanAlt = msg;
        if (ok)
        {
            NuevoEanAltTexto = string.Empty;
            NuevoEanAltDescTexto = string.Empty;
            await CargarCodigosAlternativosAsync();
        }
    }

    [RelayCommand]
    private async Task EliminarCodigoAlternativoAsync(CodigoAlternativoDto? item)
    {
        if (item is null) return;
        var (ok, err) = await _api.EliminarCodigoAlternativoAsync(item.Id);
        MensajeEanAlt = ok ? "Código alternativo eliminado." : (err ?? "No se pudo eliminar.");
        if (ok) await CargarCodigosAlternativosAsync();
    }

    // ========================================================================
    // 4. GASTOS OPERATIVOS Y RESULTADO NETO REAL (Bloque 3)
    // ========================================================================
    public ObservableCollection<GastoOperativoDto> GastosOperativos { get; } = new();
    public ObservableCollection<string> CategoriasGasto { get; } = new()
        { "ALQUILER", "LUZ_AGUA_GAS", "SUELDOS", "IMPUESTOS", "MANTENIMIENTO", "RETIRO_SOCIO", "OTROS" };
    public ObservableCollection<string> MediosPagoGasto { get; } = new()
        { "EFECTIVO", "TRANSFERENCIA", "DEBITO", "CREDITO" };

    [ObservableProperty] private string _gastoDesdeTexto = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1).ToString("yyyy-MM-dd");
    [ObservableProperty] private string _gastoHastaTexto = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
    [ObservableProperty] private string _gastoCategoriaSeleccionada = "OTROS";
    [ObservableProperty] private string _gastoDescripcionTexto = string.Empty;
    [ObservableProperty] private string _gastoMontoTexto = string.Empty;
    [ObservableProperty] private string _gastoMedioPagoSeleccionado = "EFECTIVO";
    [ObservableProperty] private string _mensajeGastos = string.Empty;

    [ObservableProperty] private string _netoVentasTexto = "$0,00";
    [ObservableProperty] private string _netoGananciaBrutaTexto = "$0,00";
    [ObservableProperty] private string _netoGastosTexto = "$0,00";
    [ObservableProperty] private string _netoResultadoFinalTexto = "$0,00";
    [ObservableProperty] private string _netoMargenTexto = "0,00%";

    [RelayCommand]
    private async Task CargarGastosYResultadoNetoAsync()
    {
        if (!EsAdmin) return;
        MensajeGastos = string.Empty;

        var gastos = await _api.ListarGastosAsync(GastoDesdeTexto, GastoHastaTexto);
        GastosOperativos.Clear();
        foreach (var g in gastos)
            GastosOperativos.Add(g);

        var res = await _api.ObtenerResultadoNetoAsync(GastoDesdeTexto, GastoHastaTexto);
        if (res is not null)
        {
            NetoVentasTexto = $"${res.VentasTotales:N2}";
            NetoGananciaBrutaTexto = $"${res.GananciaBruta:N2}";
            NetoGastosTexto = $"${res.GastosOperativos:N2}";
            NetoResultadoFinalTexto = $"${res.ResultadoNeto:N2}";
            NetoMargenTexto = $"{res.MargenNetoPorcentaje:N2}%";
        }
    }

    [RelayCommand]
    private async Task CrearGastoOperativoAsync()
    {
        MensajeGastos = string.Empty;
        if (string.IsNullOrWhiteSpace(GastoDescripcionTexto))
        {
            MensajeGastos = "Ingresá la descripción del gasto.";
            return;
        }
        if (!TryParseDecimal(GastoMontoTexto, out var monto) || monto <= 0m)
        {
            MensajeGastos = "Ingresá un monto mayor a cero.";
            return;
        }

        var fechaHoy = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
        var (ok, msg) = await _api.CrearGastoAsync(fechaHoy, GastoCategoriaSeleccionada, GastoDescripcionTexto.Trim(), monto, GastoMedioPagoSeleccionado);
        MensajeGastos = msg;
        if (ok)
        {
            GastoDescripcionTexto = string.Empty;
            GastoMontoTexto = string.Empty;
            await CargarGastosYResultadoNetoAsync();
        }
    }

    [RelayCommand]
    private async Task EliminarGastoOperativoAsync(GastoOperativoDto? gasto)
    {
        if (gasto is null) return;
        var (ok, err) = await _api.EliminarGastoAsync(gasto.Id);
        MensajeGastos = ok ? "Gasto eliminado." : (err ?? "No se pudo eliminar.");
        if (ok) await CargarGastosYResultadoNetoAsync();
    }

    // ========================================================================
    // 5. MERCADO PAGO QR DINÁMICO (Bloque 3)
    // ========================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarBloqueQrMpPos))]
    private bool _mpHabilitado;
    [ObservableProperty] private string _mpAccessTokenTexto = string.Empty;
    [ObservableProperty] private string _mpUserIdTexto = string.Empty;
    [ObservableProperty] private string _mpExternalPosIdTexto = string.Empty;
    [ObservableProperty] private string _mpExternalStoreIdTexto = string.Empty;
    [ObservableProperty] private string _mensajeConfigMp = string.Empty;

    [ObservableProperty] private string _mpOrdenActualRef = string.Empty;
    [ObservableProperty] private string _mpEstadoPosTexto = string.Empty;

    public bool TieneOrdenMpActiva => !string.IsNullOrWhiteSpace(MpOrdenActualRef);

    partial void OnMpOrdenActualRefChanged(string value) => OnPropertyChanged(nameof(TieneOrdenMpActiva));

    [RelayCommand]
    private async Task CargarConfigMercadoPagoAsync()
    {
        if (!EsAdmin) return;
        var cfg = await _api.ObtenerConfigMercadoPagoAsync();
        if (cfg is null) return;
        MpHabilitado = cfg.Habilitado;
        MpUserIdTexto = cfg.UserId ?? string.Empty;
        MpExternalPosIdTexto = cfg.ExternalPosId ?? string.Empty;
        MpExternalStoreIdTexto = cfg.ExternalStoreId ?? string.Empty;
        MpAccessTokenTexto = string.Empty;
    }

    [RelayCommand]
    private async Task GuardarConfigMercadoPagoAsync()
    {
        if (!EsAdmin) return;
        var (ok, msg) = await _api.GuardarConfigMercadoPagoAsync(
            MpHabilitado, MpAccessTokenTexto, MpUserIdTexto, MpExternalPosIdTexto, MpExternalStoreIdTexto);
        MensajeConfigMp = msg;
        if (ok)
        {
            MpAccessTokenTexto = string.Empty;
            MostrarToast("Mercado Pago QR", msg, ToastTipo.Exito);
        }
    }

    [RelayCommand]
    private async Task GenerarOrdenQrMpAsync()
    {
        if (TotalVenta <= 0m)
        {
            MostrarError("Agregá productos al carrito antes de generar un QR de Mercado Pago.");
            return;
        }

        MpEstadoPosTexto = "Enviando monto al QR de mostrador...";
        var cfgTerm = TerminalConfigService.CargarOCrear();
        var posOverride = string.IsNullOrWhiteSpace(cfgTerm.MercadoPagoExternalPosId) ? null : cfgTerm.MercadoPagoExternalPosId;
        var (ok, data, err) = await _api.CrearOrdenQrMercadoPagoAsync(TotalVenta, $"Compra {_terminal.Nombre}", posOverride);
        if (!ok || data is null)
        {
            MpEstadoPosTexto = err ?? "Error generando orden QR.";
            MostrarError(MpEstadoPosTexto);
            return;
        }

        MpOrdenActualRef = data.ExternalReference;
        MpEstadoPosTexto = data.Mensaje;
        MostrarToast("QR Mercado Pago", data.Mensaje, ToastTipo.Info);
    }

    [RelayCommand]
    private async Task VerificarPagoQrMpAsync()
    {
        if (string.IsNullOrWhiteSpace(MpOrdenActualRef)) return;
        var data = await _api.ConsultarEstadoQrMercadoPagoAsync(MpOrdenActualRef);
        if (data is null)
        {
            MpEstadoPosTexto = "No se pudo consultar el estado del pago.";
            return;
        }

        MpEstadoPosTexto = data.Mensaje;
        var tipo = data.Estado == "PAGADO" ? ToastTipo.Exito : ToastTipo.Info;
        MostrarToast("Estado QR MP", data.Mensaje, tipo);
    }

    // ========================================================================
    // 6. SEGUNDA PANTALLA / VISOR DE CLIENTE (Bloque 3)
    // ========================================================================
    private CustomerDisplayWindow? _visorClienteWindow;
    private readonly CustomerDisplayViewModel _visorClienteVm = new();

    [RelayCommand]
    private void AlternarVisorCliente()
    {
        if (_visorClienteWindow is not null)
        {
            _visorClienteWindow.Close();
            _visorClienteWindow = null;
            MostrarToast("Visor de cliente", "Segunda pantalla cerrada.", ToastTipo.Info);
            return;
        }

        var win = new CustomerDisplayWindow { DataContext = _visorClienteVm };
        win.Closed += (_, _) => _visorClienteWindow = null;

        // Si hay un segundo monitor conectado, posicionar automáticamente allí
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow?.Screens is { All.Count: > 1 } screens)
        {
            var secundario = screens.All[1];
            win.Position = secundario.WorkingArea.Position;
            win.WindowState = WindowState.Maximized;
        }

        _visorClienteWindow = win;
        ActualizarVisorCliente();
        win.Show();
        MostrarToast("Visor de cliente", "Segunda pantalla activada y sincronizada.", ToastTipo.Exito);
    }

    private void ActualizarVisorCliente()
    {
        if (_visorClienteWindow is null) return;
        var descMonto = Math.Max(0m, SubtotalVenta - TotalVenta);
        _visorClienteVm.ActualizarDesdeCarrito(_terminal.Nombre, Carrito, SubtotalVenta, descMonto, TotalVenta);
    }

    // ========================================================================
    // 7. BALANZA SERIE EN VIVO (RS-232 / USB-Serial) (Bloque 3)
    // ========================================================================
    [ObservableProperty] private string _termBalanzaPuertoTexto = string.Empty;
    [ObservableProperty] private string _termBalanzaBaudTexto = "9600";
    [ObservableProperty] private string _backupCarpetaExternaTexto = string.Empty;

    [RelayCommand]
    private async Task LeerPesoBalanzaEnPosAsync()
    {
        if (!ValidarPosEditable()) return;
        var cfg = TerminalConfigService.CargarOCrear();
        var (ok, pesoKg, msg) = await BalanzaSerialService.LeerPesoAsync(cfg.BalanzaPuerto, cfg.BalanzaBaudRate);
        if (!ok)
        {
            MostrarError(msg);
            return;
        }

        // Si ya hay un código en el buscador, prefijar "peso*codigo"; si hay un ítem en carrito, actualizar su cantidad
        if (!string.IsNullOrWhiteSpace(CodigoBarrasInput) && !CodigoBarrasInput.Contains('*'))
        {
            CodigoBarrasInput = $"{pesoKg.ToString("0.###", CultureInfo.InvariantCulture)}*{CodigoBarrasInput.Trim()}";
            MostrarOk($"Balanza: {pesoKg:0.000} kg aplicado al código. Presioná Enter para agregar.");
        }
        else if (Carrito.Count > 0)
        {
            Carrito[^1].Cantidad = pesoKg;
            MostrarOk($"Balanza: {pesoKg:0.000} kg aplicado a '{Carrito[^1].Descripcion}'.");
        }
        else
        {
            CodigoBarrasInput = $"{pesoKg.ToString("0.###", CultureInfo.InvariantCulture)}*";
            MostrarOk($"Balanza: {pesoKg:0.000} kg leído. Escaneá el producto.");
        }
    }

    [RelayCommand]
    private async Task ProbarBalanzaAsync()
    {
        var cfg = TerminalConfigService.CargarOCrear();
        var (ok, _, msg) = await BalanzaSerialService.LeerPesoAsync(cfg.BalanzaPuerto, cfg.BalanzaBaudRate);
        MensajeConfigTerminal = msg;
        MostrarToast(ok ? "Balanza OK" : "Balanza", msg, ok ? ToastTipo.Exito : ToastTipo.Advertencia);
    }
}
