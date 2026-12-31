using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public record PoliticaAnulacionFiadoOpcion(string Codigo, string Titulo);
public record AccesoRapidoPosItem(string Etiqueta, string Filtro);

public partial class MainWindowViewModel
{
    public ObservableCollection<AccesoRapidoPosItem> AccesosRapidosPos { get; } = new()
    {
        new("Panadería", "Pan"),
        new("Verdulería", "Verdura"),
        new("Bolsa", "Bolsa"),
        new("Hielo", "Hielo"),
        new("Carnicería", "Carne"),
        new("Bebidas", "Bebida")
    };

    [ObservableProperty] private string _accesosRapidosPosTexto =
        "Panadería:Pan,Verdulería:Verdura,Bolsa:Bolsa,Hielo:Hielo,Carnicería:Carne,Bebidas:Bebida";

    public bool HayAccesosRapidosPos => AccesosRapidosPos.Count > 0;

    // Revelación progresiva en POS (ocultar controles no usados para cajero)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarSelectorClienteExpandidoPos))]
    private bool _clientePosExpandidoManual;

    public bool MostrarSelectorListaPreciosPos => ListasPrecios.Count > 1;
    public bool MostrarBotonBalanzaPos => !string.IsNullOrWhiteSpace(TermBalanzaPuertoTexto);
    public bool MostrarBloqueQrMpPos => EsMedioQr && MpHabilitado;
    public bool MostrarSelectorClienteExpandidoPos =>
        ClientePosExpandidoManual || EsMedioCtaCte || MostrarAdvertenciaTopeDniArca ||
        (ClientePosSeleccionado is not null && ClientePosSeleccionado.Id > 0);
    public string ClientePosResumenTexto =>
        ClientePosSeleccionado is not null && ClientePosSeleccionado.Id > 0
            ? ClientePosSeleccionado.EtiquetaPos
            : "Consumidor Final";

    [RelayCommand]
    private void AlternarSelectorClientePos()
    {
        ClientePosExpandidoManual = !ClientePosExpandidoManual;
        if (ClientePosExpandidoManual)
            _ = CargarClientesPosSiNecesarioAsync();
    }

    private void ParsearAccesosRapidosPos(string? raw)
    {
        AccesosRapidosPos.Clear();
        var texto = (raw ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(texto))
        {
            foreach (var parte in texto.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var sep = parte.IndexOf(':');
                var etiqueta = sep > 0 ? parte[..sep].Trim() : parte.Trim();
                var filtro = sep > 0 ? parte[(sep + 1)..].Trim() : etiqueta;
                if (!string.IsNullOrWhiteSpace(etiqueta))
                    AccesosRapidosPos.Add(new AccesoRapidoPosItem(etiqueta, string.IsNullOrWhiteSpace(filtro) ? etiqueta : filtro));
            }
        }
        OnPropertyChanged(nameof(HayAccesosRapidosPos));
    }
    public ObservableCollection<PoliticaAnulacionFiadoOpcion> PoliticasAnulacionFiado { get; } = new()
    {
        new("ELEGIBLE", "Elegir al anular (saldo a favor o devolver efectivo)"),
        new("SALDO_A_FAVOR", "Saldo a favor en Cuenta Corriente automáticamente"),
        new("DEVOLVER_EFECTIVO", "Devolver en efectivo desde la caja abierta actual"),
        new("SOLO_DEVOLUCIONES", "Bloquear anulación directa y usar Devoluciones")
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarSelectorResolucionFiadoAnulacion))]
    private PoliticaAnulacionFiadoOpcion _politicaAnulacionFiadoSeleccionada =
        new("ELEGIBLE", "Elegir al anular (saldo a favor o devolver efectivo)");

    // --- Configuración operativa (desde servidor) ---
    [ObservableProperty] private bool _permitirVentaSinStock = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarArqueoCiegoCajero))]
    [NotifyPropertyChangedFor(nameof(MostrarDetalleArqueoCaja))]
    private bool _arqueoCiegoCajero = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarAdvertenciaTopeDniArca))]
    [NotifyPropertyChangedFor(nameof(TextoAdvertenciaTopeDniArca))]
    private decimal _topeConsumidorFinalSinDni = 344488m;

    [ObservableProperty] private string _topeConsumidorFinalSinDniTexto = "344488";
    [ObservableProperty] private bool _facturarAutomaticoAlCobrar;
    [ObservableProperty] private string _monitorActivaSegundosTexto = "30";
    [ObservableProperty] private string _monitorParadaMinutosTexto = "3";
    [ObservableProperty] private string _monitorOfflineSegundosTexto = "45";
    [ObservableProperty] private string _monitorTopeEfectivoTexto = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeAdmin))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeSupervisor))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    [NotifyPropertyChangedFor(nameof(MostrarBotonIrAPosDesdeDashboard))]
    [NotifyPropertyChangedFor(nameof(PuedeAbrirPosDesdeBackOffice))]
    [NotifyPropertyChangedFor(nameof(MostrarAvisoModoCajeroOffAdmin))]
    [NotifyPropertyChangedFor(nameof(TextoEstadoModoCajeroAdmin))]
    private bool _adminModoCajero;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeAdmin))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeSupervisor))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    private bool _adminEnVistaPos;

    partial void OnAdminModoCajeroChanged(bool value)
    {
        if (!value && EsAdmin)
            AdminEnVistaPos = false;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeAdmin))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeSupervisor))]
    [NotifyPropertyChangedFor(nameof(MostrarBackOfficeShell))]
    [NotifyPropertyChangedFor(nameof(MostrarVistaPos))]
    private bool _guiaForzarVistaPos;

    public bool MostrarBackOfficeAdmin => EstaAutenticado && EsAdmin && !GuiaForzarVistaPos && (!AdminModoCajero || !AdminEnVistaPos);
    public bool MostrarBackOfficeSupervisor => EstaAutenticado && EsSupervisor && !GuiaForzarVistaPos && !AdminEnVistaPos;
    public bool MostrarBackOfficeShell => MostrarBackOfficeAdmin || MostrarBackOfficeSupervisor;
    public bool MostrarVistaPos => EstaAutenticado && !MostrarBackOfficeShell;
    public bool MostrarBotonIrAPosDesdeDashboard => !EsAdmin || AdminModoCajero;
    public bool PuedeAbrirPosDesdeBackOffice => EsSupervisor || (EsAdmin && AdminModoCajero);
    public bool MostrarAvisoModoCajeroOffAdmin => EsAdmin && !AdminModoCajero;
    public string BadgeRolBackOfficeTexto => EsAdmin ? "ADMIN" : "SUPERVISOR";
    public string SubtituloRolBackOfficeTexto => EsAdmin ? "Back-Office Ejecutivo" : "Panel Operativo de Piso";
    public string TextoBotonVolverBackOffice => EsAdmin ? "← Back-Office" : "← Panel Supervisor";
    public string TextoEstadoModoCajeroAdmin => AdminModoCajero ? "Modo Cajero: ON" : "Modo Cajero: OFF";

    [ObservableProperty] private string _mensajeConfigOperativa = string.Empty;

    [RelayCommand]
    private void EntrarAlPosComoAdmin()
    {
        if (!PuedeGestionOperativa) return;
        if (EsAdmin && !AdminModoCajero)
        {
            MostrarToast("Modo Cajero desactivado", "Activalo desde Configuración → Operación de Piso para operar caja como ADMIN.", ToastTipo.Info);
            return;
        }
        CerrarTodosLosModales();
        AdminEnVistaPos = true;
    }

    [RelayCommand]
    private async Task VolverAlBackOfficeAdminAsync()
    {
        if (!PuedeGestionOperativa) return;
        CerrarTodosLosModales();
        AdminEnVistaPos = false;
        if (EsAdmin)
        {
            MostrarPanelDashboard = true;
            await CargarDashboardAsync();
        }
        else if (EsSupervisor)
        {
            await CargarResumenSupervisorAsync();
        }
    }

    [RelayCommand]
    private async Task AbrirConfigOperacionPisoAsync()
    {
        if (!EsAdmin) return;
        await AbrirPanelMantenimientoAsync();
        MantenimientoTabSeleccionado = 0; // Operación de Piso
    }

    public bool MostrarArqueoCiegoCajero => HayCajaAbierta && ArqueoCiegoCajero && !PuedeGestionOperativa;
    public bool MostrarDetalleArqueoCaja => HayArqueoCajaActual && (!ArqueoCiegoCajero || PuedeGestionOperativa);

    public bool MostrarAdvertenciaTopeDniArca
    {
        get
        {
            if (TopeConsumidorFinalSinDni <= 0m || TotalVenta <= TopeConsumidorFinalSinDni)
                return false;
            var dni = ClientePosSeleccionado?.DniCuit ?? string.Empty;
            var digitos = new string(dni.Where(char.IsDigit).ToArray());
            return digitos.Length < 7;
        }
    }

    public string TextoAdvertenciaTopeDniArca =>
        $"Venta superior a ${TopeConsumidorFinalSinDni:N2}: normativa ARCA exige cliente con DNI/CUIT para facturar.";

    // --- Configuración de Terminal, Red e Impresora (local terminal.json) ---
    [ObservableProperty] private string _termMercadoPagoExternalPosIdTexto = string.Empty;
    public ObservableCollection<string> ModosRedTerminal { get; } = new() { "LOCAL (Servidor / Caja Principal)", "RED_LAN (Caja Secundaria)" };
    public ObservableCollection<string> ModosImpresoraTerminal { get; } = new() { "ARCHIVO", "SISTEMA", "TCP", "DISPOSITIVO" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EsTerminalRedLan))]
    private string _termModoRedSeleccionado = "LOCAL (Servidor / Caja Principal)";

    public bool EsTerminalRedLan => TermModoRedSeleccionado.StartsWith("RED_LAN", StringComparison.Ordinal);

    [ObservableProperty] private string _termApiUrlTexto = "https://192.168.1.10:5443";
    [ObservableProperty] private string _termServerCertThumbprintTexto = string.Empty;
    [ObservableProperty] private string _termNombreTexto = "Caja 1";
    [ObservableProperty] private string _termSucursalIdTexto = "1";
    [ObservableProperty] private string _termNumeroCajaTexto = "1";
    [ObservableProperty] private string _termImpresoraModoSeleccionado = "ARCHIVO";
    [ObservableProperty] private string _termImpresoraDestinoTexto = string.Empty;
    [ObservableProperty] private string _termAnchoTicketTexto = "42";
    [ObservableProperty] private bool _termAbrirCajonAlCobrar = true;
    [ObservableProperty] private bool _termImprimirTicketAlCobrar = true;
    [ObservableProperty] private string _mensajeConfigTerminal = string.Empty;

    private async Task CargarConfiguracionOperativaAsync()
    {
        var cfg = await _api.ObtenerConfiguracionOperativaAsync();
        PermitirVentaSinStock = cfg.PermitirVentaSinStock;
        ArqueoCiegoCajero = cfg.ArqueoCiegoCajero;
        TopeConsumidorFinalSinDni = cfg.TopeConsumidorFinalSinDni;
        TopeConsumidorFinalSinDniTexto = cfg.TopeConsumidorFinalSinDni.ToString("0.##", CultureInfo.InvariantCulture);
        FacturarAutomaticoAlCobrar = cfg.FacturarAutomaticoAlCobrar;
        AdminModoCajero = cfg.AdminModoCajero;
        if (!AdminModoCajero)
            AdminEnVistaPos = false;
        AccesosRapidosPosTexto = cfg.AccesosRapidosPos ?? string.Empty;
        ParsearAccesosRapidosPos(AccesosRapidosPosTexto);
        MonitorActivaSegundosTexto = cfg.MonitorActivaSegundos.ToString(CultureInfo.InvariantCulture);
        MonitorParadaMinutosTexto = cfg.MonitorParadaMinutos.ToString(CultureInfo.InvariantCulture);
        MonitorOfflineSegundosTexto = cfg.MonitorOfflineSegundos.ToString(CultureInfo.InvariantCulture);
        MonitorTopeEfectivoTexto = cfg.MonitorTopeEfectivo.ToString("0.##", CultureInfo.InvariantCulture);
        BackupCarpetaExternaTexto = cfg.BackupCarpetaExterna ?? string.Empty;
        var polMatch = PoliticasAnulacionFiado.FirstOrDefault(
            p => string.Equals(p.Codigo, cfg.PoliticaAnulacionFiadoPagado, StringComparison.OrdinalIgnoreCase));
        if (polMatch is not null)
            PoliticaAnulacionFiadoSeleccionada = polMatch;

        var fiscalCfg = await _api.GetConfigFiscalAsync();
        if (fiscalCfg is not null)
            FiscalModoAfip = fiscalCfg.ModoAfip;

        CargarConfigTerminalEnFormulario();
        if (EsAdmin)
            await CargarConfigMercadoPagoAsync();
    }

    private void CargarConfigTerminalEnFormulario()
    {
        var actual = TerminalConfigService.CargarOCrear();
        var esIpc = IpcTransport.EsIpc(actual.ApiUrl);
        TermModoRedSeleccionado = esIpc ? ModosRedTerminal[0] : ModosRedTerminal[1];
        TermApiUrlTexto = esIpc ? "https://192.168.1.10:5443" : actual.ApiUrl;
        TermServerCertThumbprintTexto = actual.ServerCertThumbprint;
        TermNombreTexto = actual.Nombre;
        TermSucursalIdTexto = actual.SucursalId.ToString();
        TermNumeroCajaTexto = actual.NumeroCaja.ToString();
        TermImpresoraModoSeleccionado = ModosImpresoraTerminal.Contains(actual.ImpresoraModo)
            ? actual.ImpresoraModo
            : "ARCHIVO";
        TermImpresoraDestinoTexto = actual.ImpresoraDestino;
        TermAnchoTicketTexto = actual.AnchoTicketChars.ToString();
        TermAbrirCajonAlCobrar = actual.AbrirCajonAlCobrar;
        TermImprimirTicketAlCobrar = actual.ImprimirTicketAlCobrar;
        TermBalanzaPuertoTexto = actual.BalanzaPuerto;
        TermBalanzaBaudTexto = actual.BalanzaBaudRate.ToString();
        TermMercadoPagoExternalPosIdTexto = actual.MercadoPagoExternalPosId;
        OnPropertyChanged(nameof(MostrarBotonBalanzaPos));
        OnPropertyChanged(nameof(MostrarBloqueQrMpPos));
        OnPropertyChanged(nameof(MostrarSelectorListaPreciosPos));
    }

    [RelayCommand]
    private async Task GuardarConfiguracionOperativaAsync()
    {
        if (!EsAdmin) return;
        MensajeConfigOperativa = string.Empty;

        if (!TryParseDecimal(TopeConsumidorFinalSinDniTexto, out var tope) || tope < 0m)
        {
            MensajeConfigOperativa = "El tope ARCA sin DNI debe ser un número mayor o igual a 0 (0 desactiva el control).";
            return;
        }

        if (!int.TryParse(MonitorActivaSegundosTexto.Trim(), out var monAct) || monAct < 10 || monAct > 300)
        {
            MensajeConfigOperativa = "Monitor: segundos para estado ACTIVA debe estar entre 10 y 300.";
            return;
        }
        if (!int.TryParse(MonitorParadaMinutosTexto.Trim(), out var monPar) || monPar < 1 || monPar > 60)
        {
            MensajeConfigOperativa = "Monitor: minutos para estado PARADA debe estar entre 1 y 60.";
            return;
        }
        if (!int.TryParse(MonitorOfflineSegundosTexto.Trim(), out var monOff) || monOff < 15 || monOff > 300)
        {
            MensajeConfigOperativa = "Monitor: segundos para SIN CONEXIÓN debe estar entre 15 y 300.";
            return;
        }
        if (!TryParseDecimal(MonitorTopeEfectivoTexto, out var monTopeEf) || monTopeEf < 0m)
        {
            MensajeConfigOperativa = "Monitor: el tope de efectivo en cajón debe ser >= 0 (0 desactiva la alerta).";
            return;
        }

        var dto = new ConfiguracionOperativaDto(
            PermitirVentaSinStock,
            ArqueoCiegoCajero,
            tope,
            FacturarAutomaticoAlCobrar,
            string.IsNullOrWhiteSpace(BackupCarpetaExternaTexto) ? null : BackupCarpetaExternaTexto.Trim(),
            PoliticaAnulacionFiadoSeleccionada?.Codigo ?? "ELEGIBLE",
            AdminModoCajero,
            AccesosRapidosPosTexto,
            monAct,
            monPar,
            monOff,
            monTopeEf);

        var (ok, msg) = await _api.GuardarConfiguracionOperativaAsync(dto);
        MensajeConfigOperativa = msg;
        if (ok)
        {
            TopeConsumidorFinalSinDni = tope;
            ParsearAccesosRapidosPos(AccesosRapidosPosTexto);
            if (!AdminModoCajero)
                AdminEnVistaPos = false;
            MostrarToast("Operación de piso", msg, ToastTipo.Exito);
        }
    }

    [RelayCommand]
    private void GuardarConfigTerminal()
    {
        MensajeConfigTerminal = string.Empty;

        if (!long.TryParse(TermSucursalIdTexto.Trim(), out var sucId) || sucId <= 0)
        {
            MensajeConfigTerminal = "Ingresá un ID de sucursal válido (> 0).";
            return;
        }

        if (!short.TryParse(TermNumeroCajaTexto.Trim(), out var numCaja) || numCaja <= 0)
        {
            MensajeConfigTerminal = "Ingresá un número de caja válido (> 0).";
            return;
        }

        if (!int.TryParse(TermAnchoTicketTexto.Trim(), out var ancho) || ancho < 24 || ancho > 64)
        {
            MensajeConfigTerminal = "El ancho del ticket debe estar entre 24 y 64 caracteres (32 para 58mm, 42/48 para 80mm).";
            return;
        }

        var apiUrl = EsTerminalRedLan ? TermApiUrlTexto.Trim() : IpcTransport.LocalUri;
        if (EsTerminalRedLan && (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri) ||
                                 (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            MensajeConfigTerminal = "Ingresá una URL de servidor válida (ej: https://192.168.1.10:5443).";
            return;
        }

        var huella = EsTerminalRedLan ? IpcTransport.NormalizarHuellaSha256(TermServerCertThumbprintTexto) : string.Empty;
        if (!string.IsNullOrEmpty(huella) && huella.Length != 64)
        {
            MensajeConfigTerminal = "La huella TLS SHA-256 debe tener exactamente 64 caracteres hexadecimales (o dejarse vacía si el certificado ya está instalado en Windows).";
            return;
        }

        var baud = int.TryParse(TermBalanzaBaudTexto.Trim(), out var b) && b > 0 ? b : 9600;
        var nueva = new TerminalConfig(
            SucursalId: sucId,
            NumeroCaja: numCaja,
            Nombre: string.IsNullOrWhiteSpace(TermNombreTexto) ? $"Caja {numCaja}" : TermNombreTexto.Trim(),
            ApiUrl: apiUrl,
            ImpresoraModo: TermImpresoraModoSeleccionado,
            ImpresoraDestino: (TermImpresoraDestinoTexto ?? string.Empty).Trim(),
            AnchoTicketChars: ancho,
            AbrirCajonAlCobrar: TermAbrirCajonAlCobrar,
            ImprimirTicketAlCobrar: TermImprimirTicketAlCobrar,
            BalanzaPuerto: (TermBalanzaPuertoTexto ?? string.Empty).Trim(),
            BalanzaBaudRate: baud,
            ServerCertThumbprint: huella,
            MercadoPagoExternalPosId: (TermMercadoPagoExternalPosIdTexto ?? string.Empty).Trim());

        TerminalConfigService.Guardar(nueva);
        _imprimirTicketAlCobrarOverride = nueva.ImprimirTicketAlCobrar;
        OnPropertyChanged(nameof(ImprimirTicketAlCobrar));
        OnPropertyChanged(nameof(TextoImpresionAuto));
        OnPropertyChanged(nameof(MostrarBotonBalanzaPos));

        var cambioRed = !string.Equals(_terminal.ApiUrl, nueva.ApiUrl, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(_terminal.ServerCertThumbprint, nueva.ServerCertThumbprint, StringComparison.OrdinalIgnoreCase);
        MensajeConfigTerminal = cambioRed
            ? "Configuración guardada. Reiniciá la app para conectar a la nueva dirección de servidor."
            : "Configuración de terminal e impresora guardada correctamente.";
        MostrarToast("Terminal guardada", MensajeConfigTerminal, ToastTipo.Exito);
    }

    [RelayCommand]
    private async Task ProbarConexionServidorAsync()
    {
        var apiUrl = EsTerminalRedLan ? TermApiUrlTexto.Trim() : IpcTransport.LocalUri;
        var huella = EsTerminalRedLan ? IpcTransport.NormalizarHuellaSha256(TermServerCertThumbprintTexto) : string.Empty;
        try
        {
            using var http = IpcTransport.CrearHttpClient(apiUrl, TimeSpan.FromSeconds(5), serverCertThumbprint: huella);
            using var resp = await http.GetAsync("/api/v1/health");
            if (resp.IsSuccessStatusCode)
            {
                MensajeConfigTerminal = $"Conexión exitosa con el servidor ({apiUrl}).";
                MostrarToast("Servidor conectado", MensajeConfigTerminal, ToastTipo.Exito);
            }
            else
            {
                MensajeConfigTerminal = $"El servidor respondió HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                MostrarToast("Error de servidor", MensajeConfigTerminal, ToastTipo.Error);
            }
        }
        catch (Exception ex)
        {
            MensajeConfigTerminal = $"No se pudo conectar a {apiUrl}: {ex.Message}";
            MostrarToast("Sin conexión", MensajeConfigTerminal, ToastTipo.Error);
        }
    }

    [RelayCommand]
    private async Task ProbarImpresoraAsync()
    {
        var cfg = TerminalConfigService.CargarOCrear();
        var (ok, msg) = await EscPosPrinterService.ImprimirPruebaAsync(cfg);
        MensajeConfigTerminal = msg;
        MostrarToast(ok ? "Prueba de impresora" : "Error de impresora", msg, ok ? ToastTipo.Exito : ToastTipo.Error);
    }

    [RelayCommand]
    private async Task ProbarCajonAsync()
    {
        var cfg = TerminalConfigService.CargarOCrear();
        var (ok, msg) = await EscPosPrinterService.AbrirCajonAsync(cfg);
        MensajeConfigTerminal = msg;
        MostrarToast(ok ? "Prueba de cajón" : "Error de cajón", msg, ok ? ToastTipo.Exito : ToastTipo.Error);
    }

    [RelayCommand]
    private async Task ImprimirFacturaA4SeleccionadaAsync()
    {
        if (VentaSeleccionadaDetalle is null)
        {
            MensajeVentas = "Seleccioná una venta para generar la Factura A4.";
            return;
        }

        var fiscal = await _api.GetConfigFiscalAsync();
        var comprobante = ComprobantesFiscales.FirstOrDefault(c => c.VentaId == VentaSeleccionadaDetalle.Id);
        if (comprobante is null)
        {
            var lista = await _api.ListarComprobantesFiscalesAsync(100);
            comprobante = lista.FirstOrDefault(c => c.VentaId == VentaSeleccionadaDetalle.Id);
        }

        var ruta = TicketService.GenerarYAbrirFacturaA4(
            VentaSeleccionadaDetalle,
            fiscal,
            comprobante,
            _terminal.Nombre);

        MensajeVentas = $"Factura A4 generada y abierta: {ruta}";
    }
}
