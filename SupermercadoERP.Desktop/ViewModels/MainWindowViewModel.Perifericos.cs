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
        var comprobante = ComprobantesFiscales.FirstOrDefault(c => c.VentaId == ventaId);
        if (comprobante is null)
        {
            var lista = await _api.ListarComprobantesFiscalesAsync(50);
            comprobante = lista.FirstOrDefault(c => c.VentaId == ventaId);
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
        var comprobante = ComprobantesFiscales.FirstOrDefault(c => c.VentaId == VentaSeleccionadaDetalle.Id);
        if (comprobante is null)
        {
            var lista = await _api.ListarComprobantesFiscalesAsync(100);
            comprobante = lista.FirstOrDefault(c => c.VentaId == VentaSeleccionadaDetalle.Id);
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
}
