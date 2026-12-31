using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private bool? _imprimirTicketAlCobrarOverride;

    public bool ImprimirTicketAlCobrar
    {
        get => _imprimirTicketAlCobrarOverride ?? _terminal.ImprimirTicketAlCobrar;
        set
        {
            if (ImprimirTicketAlCobrar == value) return;
            _imprimirTicketAlCobrarOverride = value;
            TerminalConfigService.Guardar(_terminal with { ImprimirTicketAlCobrar = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(TextoImpresionAuto));
        }
    }

    public string TextoImpresionAuto => ImprimirTicketAlCobrar
        ? "Impresión auto: ON"
        : "Impresión auto: OFF";

    [RelayCommand]
    private void AlternarImpresionAutomatica()
    {
        ImprimirTicketAlCobrar = !ImprimirTicketAlCobrar;
    }

    [RelayCommand]
    private async Task AbrirCajonDineroAsync()
    {
        if (!EsAdmin && !EsSupervisor)
        {
            SolicitarAutorizacionSupervisor(
                "Abrir cajón de dinero sin venta",
                EjecutarAbrirCajonDineroAsync);
            return;
        }

        await EjecutarAbrirCajonDineroAsync();
    }

    private async Task EjecutarAbrirCajonDineroAsync()
    {
        var cfgTerm = TerminalConfigService.CargarOCrear();
        var (ok, msg) = await EscPosPrinterService.AbrirCajonAsync(cfgTerm);
        EsError = !ok;
        MensajeEstado = ok ? $"Cajón: {msg}" : msg;
        if (ok)
        {
            _ = _api.RegistrarAuditoriaSilenciosaAsync(
                "ABRIR_CAJON_MANUAL",
                "POS_CAJON",
                CajaActual?.Id.ToString(),
                "Apertura manual de cajón de dinero",
                cfgTerm.Nombre);
        }
    }

    private async Task<(bool Ok, string Mensaje)> ImprimirVentaAutomaticaAsync(long ventaId)
    {
        var cfgTerm = TerminalConfigService.CargarOCrear();
        var detalle = await _api.ObtenerVentaPorIdAsync(ventaId);
        if (detalle is null)
            return (false, "No se pudo obtener el detalle de la venta para imprimir.");

        var fiscal = await _api.GetConfigFiscalAsync();
        var comprobante = TicketService.SeleccionarFacturaPrincipal(ComprobantesFiscales, ventaId);
        if (comprobante is null)
        {
            var lista = await _api.ListarComprobantesFiscalesAsync(50);
            comprobante = TicketService.SeleccionarFacturaPrincipal(lista, ventaId);
        }

        var texto = TicketService.ConstruirTextoTermico(
            detalle,
            cfgTerm.AnchoTicketChars,
            cfgTerm.Nombre,
            fiscal,
            comprobante);

        return await EscPosPrinterService.ImprimirTicketAsync(
            cfgTerm,
            texto,
            abrirCajon: cfgTerm.AbrirCajonAlCobrar,
            qrUrl: TicketService.EsComprobanteSimulado(comprobante) ? null : comprobante?.QrUrl);
    }

    [RelayCommand]
    private async Task ImprimirTicketTermicoSeleccionadoAsync()
    {
        if (VentaSeleccionadaDetalle is null)
        {
            MensajeVentas = "Seleccioná una venta para imprimir en impresora térmica.";
            return;
        }

        var cfgTerm = TerminalConfigService.CargarOCrear();
        var fiscal = await _api.GetConfigFiscalAsync();
        var comprobante = TicketService.SeleccionarFacturaPrincipal(ComprobantesFiscales, VentaSeleccionadaDetalle.Id);
        if (comprobante is null)
        {
            var lista = await _api.ListarComprobantesFiscalesAsync(100);
            comprobante = TicketService.SeleccionarFacturaPrincipal(lista, VentaSeleccionadaDetalle.Id);
        }

        var texto = TicketService.ConstruirTextoTermico(
            VentaSeleccionadaDetalle,
            cfgTerm.AnchoTicketChars,
            cfgTerm.Nombre,
            fiscal,
            comprobante);

        var (ok, msg) = await EscPosPrinterService.ImprimirTicketAsync(
            cfgTerm, texto, abrirCajon: false,
            qrUrl: TicketService.EsComprobanteSimulado(comprobante) ? null : comprobante?.QrUrl);

        MensajeVentas = ok ? $"Ticket ESC/POS: {msg}" : msg;
    }

    [RelayCommand]
    private async Task ImprimirArqueoSeleccionadoAsync()
    {
        var arqueo = ArqueoSeleccionado ?? ArqueoCajaActual;
        if (arqueo is null)
        {
            MensajeCajaAvanzada = "Seleccioná una caja para imprimir su arqueo o cierre.";
            return;
        }

        var cfgTerm = TerminalConfigService.CargarOCrear();
        var fiscal = await _api.GetConfigFiscalAsync();
        var texto = TicketService.ConstruirTextoArqueoCaja(arqueo, cfgTerm.AnchoTicketChars, cfgTerm.Nombre, fiscal);
        var (ok, msg) = await EscPosPrinterService.ImprimirTicketAsync(cfgTerm, texto, abrirCajon: false);
        MensajeCajaAvanzada = ok ? $"Arqueo Caja #{arqueo.CajaId} enviado a impresora: {msg}" : msg;
        MostrarToast(ok ? "Arqueo impreso" : "Error de impresión", MensajeCajaAvanzada, ok ? ToastTipo.Exito : ToastTipo.Advertencia);
    }

    [RelayCommand]
    private async Task ImprimirReciboMovimientoClienteAsync(MovimientoCuentaCorrienteDto? mov)
    {
        if (mov is null || ClienteSeleccionado is null)
            return;

        var cfgTerm = TerminalConfigService.CargarOCrear();
        var fiscal = await _api.GetConfigFiscalAsync();
        var texto = TicketService.ConstruirTextoReciboCuentaCorriente(ClienteSeleccionado, mov, cfgTerm.AnchoTicketChars, cfgTerm.Nombre, fiscal);
        var (ok, msg) = await EscPosPrinterService.ImprimirTicketAsync(cfgTerm, texto, abrirCajon: false);
        MensajeClientes = ok ? $"Recibo #{mov.Id} enviado a impresora: {msg}" : msg;
        MostrarToast(ok ? "Recibo Cta. Cte. impreso" : "Error de impresión", MensajeClientes, ok ? ToastTipo.Exito : ToastTipo.Advertencia);
    }

    [RelayCommand]
    private async Task ImprimirComprobanteDevolucionAsync(DevolucionResumenDto? dev)
    {
        if (dev is null || VentaSeleccionadaDetalle is null)
            return;

        var cfgTerm = TerminalConfigService.CargarOCrear();
        var fiscal = await _api.GetConfigFiscalAsync();
        var lista = await _api.ListarComprobantesFiscalesAsync(100);
        var nc = TicketService.SeleccionarNotaCredito(lista, dev.VentaId, dev.TotalReintegrado);
        var texto = TicketService.ConstruirTextoDevolucionNotaCredito(
            VentaSeleccionadaDetalle, dev, cfgTerm.AnchoTicketChars, cfgTerm.Nombre, fiscal, nc);
        var (ok, msg) = await EscPosPrinterService.ImprimirTicketAsync(
            cfgTerm,
            texto,
            abrirCajon: false,
            qrUrl: TicketService.EsComprobanteSimulado(nc) ? null : nc?.QrUrl);
        MensajeVentas = ok ? $"Comprobante de devolución #{dev.Id} enviado a impresora: {msg}" : msg;
        MostrarToast(ok ? "Comprobante impreso" : "Error de impresión", MensajeVentas, ok ? ToastTipo.Exito : ToastTipo.Advertencia);
    }
}
