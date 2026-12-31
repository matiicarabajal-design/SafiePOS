using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class DevolucionItemEditViewModel : ObservableObject
{
    public long ProductoId { get; init; }
    public string Descripcion { get; init; } = string.Empty;
    public decimal CantidadVendida { get; init; }
    public decimal CantidadYaDevuelta { get; init; }
    public decimal CantidadDisponible => Math.Max(0m, CantidadVendida - CantidadYaDevuelta);
    public decimal PrecioUnitarioEfectivo { get; init; }
    public Action? OnChanged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CantidadADevolver))]
    [NotifyPropertyChangedFor(nameof(SubtotalEstimado))]
    private string _cantidadTexto = "0";

    public decimal CantidadADevolver
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CantidadTexto)) return 0m;
            return decimal.TryParse(
                CantidadTexto.Replace(',', '.'),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out var v) && v > 0m ? v : 0m;
        }
    }

    public decimal SubtotalEstimado =>
        Math.Round(Math.Min(CantidadADevolver, CantidadDisponible) * PrecioUnitarioEfectivo, 2, MidpointRounding.AwayFromZero);

    public bool Validar(out decimal cantidad)
    {
        if (string.IsNullOrWhiteSpace(CantidadTexto))
        {
            cantidad = 0m;
            return true;
        }

        if (!decimal.TryParse(
                CantidadTexto.Replace(',', '.'),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out var v) || v < 0m)
        {
            cantidad = 0m;
            return false;
        }

        cantidad = v;
        return v <= CantidadDisponible;
    }

    partial void OnCantidadTextoChanged(string value) => OnChanged?.Invoke();
}

public partial class MainWindowViewModel
{
    public ObservableCollection<DevolucionItemEditViewModel> ItemsParaDevolver { get; } = new();
    public ObservableCollection<DevolucionResumenDto> DevolucionesDeVenta { get; } = new();
    public ObservableCollection<ContracargoPendienteDto> ContracargosPendientes { get; } = new();

    // --- Filtros y paginación de Ventas (Fase 1) ---
    [ObservableProperty] private string _ventasFiltroTexto = string.Empty;
    [ObservableProperty] private string _ventasFiltroDesdeTexto = string.Empty;
    [ObservableProperty] private string _ventasFiltroHastaTexto = string.Empty;
    [ObservableProperty] private string _ventasFiltroEstadoSeleccionado = "TODOS";
    [ObservableProperty] private MedioPagoOpcion? _ventasFiltroMedioSeleccionado;
    [ObservableProperty] private int _ventasPaginaActual = 1;
    [ObservableProperty] private int _ventasTotalPaginas = 1;
    [ObservableProperty] private int _ventasTotalRegistros;
    [ObservableProperty] private string _ventasPaginacionTexto = "Página 1 de 1";

    public ObservableCollection<string> VentasEstadosFiltro { get; } = new() { "TODOS", "COMPLETADA", "ANULADA" };

    public bool VentasTienePaginaAnterior => VentasPaginaActual > 1;
    public bool VentasTienePaginaSiguiente => VentasPaginaActual < VentasTotalPaginas;

    [RelayCommand]
    private async Task BuscarVentasCommandEjecutarAsync() => await BuscarVentasFiltradasAsync(resetPagina: true);

    [RelayCommand]
    private async Task LimpiarFiltrosVentasAsync()
    {
        VentasFiltroTexto = string.Empty;
        VentasFiltroDesdeTexto = string.Empty;
        VentasFiltroHastaTexto = string.Empty;
        VentasFiltroEstadoSeleccionado = "TODOS";
        VentasFiltroMedioSeleccionado = null;
        await BuscarVentasFiltradasAsync(resetPagina: true);
    }

    [RelayCommand]
    private async Task VentasPaginaAnteriorAsync()
    {
        if (VentasPaginaActual <= 1) return;
        VentasPaginaActual--;
        await BuscarVentasFiltradasAsync(resetPagina: false);
    }

    [RelayCommand]
    private async Task VentasPaginaSiguienteAsync()
    {
        if (VentasPaginaActual >= VentasTotalPaginas) return;
        VentasPaginaActual++;
        await BuscarVentasFiltradasAsync(resetPagina: false);
    }

    private async Task BuscarVentasFiltradasAsync(bool resetPagina)
    {
        if (resetPagina) VentasPaginaActual = 1;

        var res = await _api.BuscarVentasAsync(
            q: VentasFiltroTexto,
            desde: VentasFiltroDesdeTexto,
            hasta: VentasFiltroHastaTexto,
            estado: VentasFiltroEstadoSeleccionado,
            medioPagoId: VentasFiltroMedioSeleccionado?.Id,
            page: VentasPaginaActual,
            pageSize: 40);

        VentasRecientes.Clear();
        if (res is not null)
        {
            foreach (var v in res.Items)
                VentasRecientes.Add(v);
            VentasTotalRegistros = res.TotalRegistros;
            VentasTotalPaginas = Math.Max(1, res.TotalPaginas > 0 ? res.TotalPaginas : (int)Math.Ceiling(res.TotalRegistros / 40.0));
            VentasPaginaActual = Math.Clamp(res.Page, 1, VentasTotalPaginas);
            VentasPaginacionTexto = $"Página {VentasPaginaActual} de {VentasTotalPaginas} · {VentasTotalRegistros:N0} venta(s)";
        }
        else
        {
            var fallback = await _api.ObtenerVentasRecientesAsync(50);
            foreach (var v in fallback)
                VentasRecientes.Add(v);
            VentasTotalRegistros = VentasRecientes.Count;
            VentasTotalPaginas = 1;
            VentasPaginaActual = 1;
            VentasPaginacionTexto = $"{VentasTotalRegistros:N0} venta(s)";
        }

        OnPropertyChanged(nameof(VentasTienePaginaAnterior));
        OnPropertyChanged(nameof(VentasTienePaginaSiguiente));
    }

    [ObservableProperty]
    private string _motivoAnulacionTexto = string.Empty;

    [ObservableProperty]
    private bool _mostrarConfirmacionCajaAjena;

    [ObservableProperty]
    private bool _confirmarImpactoCajaAjena;

    [ObservableProperty]
    private string _motivoDevolucionTexto = string.Empty;

    [ObservableProperty]
    private string _referenciaReversaDevolucionTexto = string.Empty;

    [ObservableProperty]
    private string _referenciaResolverContracargoTexto = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RequiereReferenciaReversaDevolucion))]
    private MedioPagoOpcion? _medioPagoDevolucionSeleccionado;

    [ObservableProperty]
    private decimal _totalEstimadoDevolucion;

    public ObservableCollection<PoliticaAnulacionFiadoOpcion> ResolucionesFiadoAnulacion { get; } = new()
    {
        new("SALDO_A_FAVOR", "Acreditar lo pagado como saldo a favor en Cta. Cte."),
        new("DEVOLVER_EFECTIVO", "Devolver lo pagado en efectivo (caja abierta actual)")
    };

    [ObservableProperty]
    private PoliticaAnulacionFiadoOpcion _resolucionFiadoAnulacionSeleccionada =
        new("SALDO_A_FAVOR", "Acreditar lo pagado como saldo a favor en Cta. Cte.");

    public bool PuedeOperarSobreVentaSeleccionada =>
        PuedeGestionOperativa && VentaSeleccionadaDetalle is not null && VentaSeleccionadaDetalle.Estado == "COMPLETADA";

    public bool MostrarSelectorResolucionFiadoAnulacion =>
        PuedeOperarSobreVentaSeleccionada
        && string.Equals(PoliticaAnulacionFiadoSeleccionada?.Codigo, "ELEGIBLE", StringComparison.OrdinalIgnoreCase)
        && VentaSeleccionadaDetalle!.Pagos.Any(p => p.MedioPagoId == 6);

    public bool RequiereReferenciaReversaDevolucion =>
        MedioPagoDevolucionSeleccionado is not null
        && MedioPagoDevolucionSeleccionado.Id != 1
        && MedioPagoDevolucionSeleccionado.Id != 6;

    public bool VentaSeleccionadaEstaAnulada =>
        VentaSeleccionadaDetalle is not null && VentaSeleccionadaDetalle.Estado == "ANULADA";

    public bool HayItemsDevolvibles => ItemsParaDevolver.Count > 0;
    public bool HayDevolucionesRegistradas => DevolucionesDeVenta.Count > 0;
    public bool HayContracargosPendientes => ContracargosPendientes.Count > 0;

    private async Task CargarDevolucionesDeVentaAsync(VentaDetalleDto? detalle)
    {
        ItemsParaDevolver.Clear();
        DevolucionesDeVenta.Clear();
        TotalEstimadoDevolucion = 0m;
        MotivoDevolucionTexto = string.Empty;
        ReferenciaReversaDevolucionTexto = string.Empty;
        MostrarConfirmacionCajaAjena = false;
        ConfirmarImpactoCajaAjena = false;
        MedioPagoDevolucionSeleccionado ??= MediosPago.FirstOrDefault();

        OnPropertyChanged(nameof(PuedeOperarSobreVentaSeleccionada));
        OnPropertyChanged(nameof(MostrarSelectorResolucionFiadoAnulacion));
        OnPropertyChanged(nameof(RequiereReferenciaReversaDevolucion));
        OnPropertyChanged(nameof(VentaSeleccionadaEstaAnulada));

        if (detalle is null)
        {
            OnPropertyChanged(nameof(HayItemsDevolvibles));
            OnPropertyChanged(nameof(HayDevolucionesRegistradas));
            return;
        }

        var factorNeto = detalle.Subtotal > 0m ? (detalle.Total / detalle.Subtotal) : 1m;
        foreach (var it in detalle.Items)
        {
            var disp = it.Cantidad - it.CantidadDevuelta;
            if (disp <= 0m) continue;

            var precioEfectivo = it.Cantidad > 0m ? (it.Subtotal / it.Cantidad) * factorNeto : 0m;
            var vmItem = new DevolucionItemEditViewModel
            {
                ProductoId = it.ProductoId,
                Descripcion = it.Descripcion,
                CantidadVendida = it.Cantidad,
                CantidadYaDevuelta = it.CantidadDevuelta,
                PrecioUnitarioEfectivo = Math.Round(precioEfectivo, 2, MidpointRounding.AwayFromZero),
                OnChanged = RecalcularTotalDevolucion
            };
            ItemsParaDevolver.Add(vmItem);
        }

        var historial = await _api.ObtenerDevolucionesVentaAsync(detalle.Id);
        foreach (var d in historial)
            DevolucionesDeVenta.Add(d);

        OnPropertyChanged(nameof(HayItemsDevolvibles));
        OnPropertyChanged(nameof(HayDevolucionesRegistradas));
    }

    private void RecalcularTotalDevolucion()
    {
        TotalEstimadoDevolucion = ItemsParaDevolver.Sum(i => i.SubtotalEstimado);
    }

    [RelayCommand]
    private async Task CargarContracargosPendientesAsync()
    {
        var lista = await _api.ObtenerContracargosAsync("PENDIENTE");
        ContracargosPendientes.Clear();
        foreach (var c in lista)
            ContracargosPendientes.Add(c);
        OnPropertyChanged(nameof(HayContracargosPendientes));
    }

    [RelayCommand]
    private async Task ResolverContracargoAsync(ContracargoPendienteDto? item)
    {
        if (item is null) return;
        var referencia = ReferenciaResolverContracargoTexto.Trim();
        if (string.IsNullOrWhiteSpace(referencia))
        {
            MensajeVentas = "Ingresá el número de cupón / lote / ID de reversa electrónica antes de marcarlo como resuelto.";
            return;
        }

        var (ok, msg) = await _api.ResolverContracargoAsync(item.Id, referencia);
        MensajeVentas = msg;
        if (ok)
        {
            ReferenciaResolverContracargoTexto = string.Empty;
            MostrarToast("Contracargo resuelto", msg, ToastTipo.Exito);
            await CargarContracargosPendientesAsync();
        }
    }

    [RelayCommand]
    private async Task ConfirmarAnularVentaSeleccionadaAsync()
    {
        if (VentaSeleccionadaDetalle is null) return;
        MensajeVentas = string.Empty;

        var motivo = MotivoAnulacionTexto.Trim();
        if (string.IsNullOrWhiteSpace(motivo))
        {
            MensajeVentas = "Ingresá el motivo de anulación antes de confirmar.";
            return;
        }

        var ventaId = VentaSeleccionadaDetalle.Id;
        long? cajaId = (HayCajaAbierta && !CajaPerteneceAOtroUsuario && CajaActual is not null)
            ? CajaActual.Id
            : null;
        var resolucion = MostrarSelectorResolucionFiadoAnulacion
            ? ResolucionFiadoAnulacionSeleccionada?.Codigo
            : null;
        var (ok, data, error) = await _api.AnularVentaAsync(ventaId, motivo, cajaId, resolucion, ConfirmarImpactoCajaAjena);
        if (!ok)
        {
            if (!string.IsNullOrWhiteSpace(error) && error.Contains("CONFIRMACION_CAJA_AJENA", StringComparison.OrdinalIgnoreCase))
            {
                MostrarConfirmacionCajaAjena = true;
                MensajeVentas = error.Replace("CONFIRMACION_CAJA_AJENA:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                MostrarToast("Confirmación requerida", "Marcá la casilla de confirmación de caja ajena y volvé a presionar Confirmar Anulación.", ToastTipo.Advertencia);
                return;
            }

            MensajeVentas = $"No se pudo anular venta #{ventaId}: {error}";
            return;
        }

        MotivoAnulacionTexto = string.Empty;
        MostrarConfirmacionCajaAjena = false;
        ConfirmarImpactoCajaAjena = false;
        await CargarVentasRecientesAsync();
        await CargarContracargosPendientesAsync();
        VentaSeleccionadaDetalle = await _api.ObtenerVentaPorIdAsync(ventaId);
        await CargarDevolucionesDeVentaAsync(VentaSeleccionadaDetalle);

        var partes = new System.Collections.Generic.List<string> { $"Venta #{ventaId} anulada y stock reingresado." };
        if (data?.NotaCredito is not null)
            partes.Add($"NC {data.NotaCredito.Letra} {data.NotaCredito.PuntoVenta:D4}-{data.NotaCredito.NumeroComprobante:D8} emitida.");
        if (data?.ContracargosPendientes is { Count: > 0 } ccs)
            partes.Add($"Se registraron {ccs.Count} contracargo(s) electrónico(s) pendiente(s) en la pestaña Contracargos.");
        if (!string.IsNullOrWhiteSpace(data?.AdvertenciaFiscal))
        {
            partes.Add($"ATENCIÓN FISCAL: {data.AdvertenciaFiscal}");
            MostrarToast("Advertencia Fiscal ARCA", data.AdvertenciaFiscal, ToastTipo.Advertencia);
        }

        MensajeVentas = string.Join(" ", partes);
    }

    [RelayCommand]
    private async Task ReintentarNotaCreditoDevolucionAsync(DevolucionResumenDto? dev)
    {
        if (dev is null) return;
        MensajeVentas = $"Emitiendo Nota de Crédito para devolución #{dev.Id}...";
        var (ok, data, msg) = await _api.EmitirNotaCreditoDevolucionAsync(dev.VentaId, dev.Id);
        if (ok && data is not null)
        {
            MensajeVentas = $"NC {data.Letra} {data.PuntoVenta:D4}-{data.NumeroComprobante:D8} emitida para devolución #{dev.Id} (CAE: {data.Cae}).";
            MostrarToast("Nota de Crédito emitida", MensajeVentas, ToastTipo.Exito);
            VentaSeleccionadaDetalle = await _api.ObtenerVentaPorIdAsync(dev.VentaId);
        }
        else
        {
            MensajeVentas = $"No se pudo emitir NC de devolución #{dev.Id}: {msg}";
            MostrarToast("Advertencia Fiscal ARCA", msg, ToastTipo.Advertencia);
        }
    }

    [RelayCommand]
    private async Task RegistrarDevolucionParcialAsync()
    {
        if (VentaSeleccionadaDetalle is null) return;
        MensajeVentas = string.Empty;

        if (VentaSeleccionadaDetalle.Estado != "COMPLETADA")
        {
            MensajeVentas = "Solo podés registrar devoluciones sobre ventas completadas.";
            return;
        }

        var motivo = MotivoDevolucionTexto.Trim();
        if (string.IsNullOrWhiteSpace(motivo))
        {
            MensajeVentas = "Ingresá el motivo de la devolución.";
            return;
        }

        var itemsReq = new System.Collections.Generic.List<RegistrarDevolucionItemRequest>();
        foreach (var row in ItemsParaDevolver)
        {
            if (!row.Validar(out var cant))
            {
                MensajeVentas = $"Cantidad inválida para '{row.Descripcion}' (máx. disponible: {row.CantidadDisponible:0.###}).";
                return;
            }
            if (cant > 0m)
                itemsReq.Add(new RegistrarDevolucionItemRequest(row.ProductoId, cant));
        }

        if (itemsReq.Count == 0)
        {
            MensajeVentas = "Indicá una cantidad mayor a 0 en al menos un producto.";
            return;
        }

        var medioId = (MedioPagoDevolucionSeleccionado ?? MediosPago[0]).Id;
        var referenciaReversa = string.IsNullOrWhiteSpace(ReferenciaReversaDevolucionTexto)
            ? null
            : ReferenciaReversaDevolucionTexto.Trim();

        long? cajaId = (HayCajaAbierta && !CajaPerteneceAOtroUsuario && CajaActual is not null)
            ? CajaActual.Id
            : null;

        var req = new RegistrarDevolucionRequest(
            CajaId: cajaId,
            MedioPagoId: medioId,
            Motivo: motivo,
            Items: itemsReq,
            ReferenciaReversa: referenciaReversa
        );

        var ventaId = VentaSeleccionadaDetalle.Id;
        var (ok, data, error) = await _api.RegistrarDevolucionAsync(ventaId, req);
        if (!ok || data is null)
        {
            MensajeVentas = $"No se pudo registrar la devolución: {error}";
            return;
        }

        await CargarVentasRecientesAsync();
        VentaSeleccionadaDetalle = await _api.ObtenerVentaPorIdAsync(ventaId);
        await CargarDevolucionesDeVentaAsync(VentaSeleccionadaDetalle);

        string msgBase;
        if (data.MontoDescontadoCuentaCorriente > 0m && data.MontoReintegradoMedio > 0m)
            msgBase = $"Devolución #{data.Id} registrada: ${data.MontoDescontadoCuentaCorriente:N2} descontados de Cuenta Corriente y ${data.MontoReintegradoMedio:N2} reintegrados.";
        else if (data.MontoDescontadoCuentaCorriente > 0m)
            msgBase = $"Devolución #{data.Id} registrada: ${data.MontoDescontadoCuentaCorriente:N2} descontados de Cuenta Corriente (sin salida de efectivo).";
        else
            msgBase = $"Devolución #{data.Id} registrada: ${data.TotalReintegrado:N2} reintegrados y stock actualizado.";

        if (!string.IsNullOrWhiteSpace(data.AdvertenciaFiscal))
        {
            MensajeVentas = $"{msgBase} ATENCIÓN FISCAL: {data.AdvertenciaFiscal}";
            MostrarToast("Advertencia Fiscal ARCA", data.AdvertenciaFiscal, ToastTipo.Advertencia);
        }
        else if (data.NotaCredito is not null)
        {
            MensajeVentas = $"{msgBase} NC {data.NotaCredito.Letra} {data.NotaCredito.PuntoVenta:D4}-{data.NotaCredito.NumeroComprobante:D8} emitida.";
        }
        else
        {
            MensajeVentas = msgBase;
        }
    }
}
