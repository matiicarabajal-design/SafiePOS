using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private readonly ObservableCollection<TarjetaSubmedioDto> _todasLasTarjetasPos = new();
    public ObservableCollection<TarjetaSubmedioDto> TarjetasDelMedioActual { get; } = new();

    [ObservableProperty] private TarjetaSubmedioDto? _tarjetaPosSeleccionada;
    [ObservableProperty] private bool _hayTarjetasParaMedioActual;
    [ObservableProperty] private bool _tienePromoTarjetaActiva;
    [ObservableProperty] private string _promoTarjetaActivaTexto = "";

    // Panel Unificado de Promociones, Combos y Tarjetas
    [ObservableProperty] private bool _mostrarPanelTarjetas;
    [ObservableProperty] private int _tarjetasTabIndex;
    [ObservableProperty] private long? _tarjetaEditId;
    [ObservableProperty] private MedioPagoOpcion? _tarjetaFormMedioPago;
    [ObservableProperty] private string _tarjetaFormNombre = "";
    [ObservableProperty] private string _tarjetaFormDescuento = "0";
    [ObservableProperty] private string _tarjetaFormDias = "TODOS";
    [ObservableProperty] private bool _tarjetaFormActiva = true;
    [ObservableProperty] private string _mensajePanelTarjetas = "";

    [ObservableProperty] private string _resumenTarjetasDesde = DateTime.Today.ToString("yyyy-MM-dd");
    [ObservableProperty] private string _resumenTarjetasHasta = DateTime.Today.ToString("yyyy-MM-dd");
    [ObservableProperty] private int _resumenTarjetasTotalOps;
    [ObservableProperty] private decimal _resumenTarjetasMontoTotal;

    public ObservableCollection<TarjetaSubmedioDto> TarjetasAdmin { get; } = new();
    public ObservableCollection<ResumenTarjetaItemDto> ResumenTarjetasDetalle { get; } = new();

    public async Task CargarTarjetasPosAsync()
    {
        var lista = await _api.ObtenerTarjetasAsync(false);
        _todasLasTarjetasPos.Clear();
        foreach (var t in lista)
            _todasLasTarjetasPos.Add(t);
        ActualizarTarjetasParaMedioActual();
    }

    public void ActualizarTarjetasParaMedioActual()
    {
        TarjetasDelMedioActual.Clear();
        if (MedioPagoSeleccionado is not null)
        {
            foreach (var t in _todasLasTarjetasPos.Where(x => x.MedioPagoId == MedioPagoSeleccionado.Id && x.Activa))
                TarjetasDelMedioActual.Add(t);
        }

        HayTarjetasParaMedioActual = TarjetasDelMedioActual.Count > 0;
        TarjetaPosSeleccionada = HayTarjetasParaMedioActual ? TarjetasDelMedioActual[0] : null;
    }

    partial void OnTarjetaPosSeleccionadaChanged(TarjetaSubmedioDto? value)
    {
        if (value is not null && value.AplicaHoy && value.DescuentoPorcentaje > 0m)
        {
            TienePromoTarjetaActiva = true;
            PromoTarjetaActivaTexto = $"Promo vigente: {value.DescuentoPorcentaje:0.##}% OFF con {value.Nombre}";
            TipoDescuentoSeleccionado = "%";
            DescuentoTexto = value.DescuentoPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);
        }
        else
        {
            TienePromoTarjetaActiva = false;
            PromoTarjetaActivaTexto = "";
        }
    }

    [RelayCommand]
    private async Task AbrirPanelTarjetasAsync()
    {
        if (!PuedeGestionOperativa) return;
        CerrarTodosLosModales();
        MostrarPanelTarjetas = true;
        MensajePanelTarjetas = "";
        TarjetasTabIndex = EsAdmin ? 0 : 1;
        TarjetaFormMedioPago ??= MediosPago.FirstOrDefault(m => m.Id != 1) ?? MediosPago.FirstOrDefault();
        if (EsAdmin)
        {
            await CargarTarjetasAdminAsync();
            await CargarResumenTarjetasAsync();
        }
        await CargarPromocionesAsync();
        await CargarCombosAsync();
    }

    [RelayCommand]
    private void CerrarPanelTarjetas() => MostrarPanelTarjetas = false;

    private async Task CargarTarjetasAdminAsync()
    {
        var lista = await _api.ObtenerTarjetasAsync(true);
        TarjetasAdmin.Clear();
        foreach (var t in lista)
            TarjetasAdmin.Add(t);
    }

    [RelayCommand]
    private void NuevaTarjeta()
    {
        TarjetaEditId = null;
        TarjetaFormNombre = "";
        TarjetaFormDescuento = "0";
        TarjetaFormDias = "TODOS";
        TarjetaFormActiva = true;
        MensajePanelTarjetas = "";
    }

    [RelayCommand]
    private void EditarTarjeta(TarjetaSubmedioDto? item)
    {
        if (item is null) return;
        TarjetaEditId = item.Id;
        TarjetaFormMedioPago = MediosPago.FirstOrDefault(m => m.Id == item.MedioPagoId);
        TarjetaFormNombre = item.Nombre;
        TarjetaFormDescuento = item.DescuentoPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);
        TarjetaFormDias = item.DiasVigencia;
        TarjetaFormActiva = item.Activa;
        MensajePanelTarjetas = $"Editando: {item.Nombre}";
    }

    [RelayCommand]
    private async Task GuardarTarjetaAsync()
    {
        if (!EsAdmin || TarjetaFormMedioPago is null) return;
        if (string.IsNullOrWhiteSpace(TarjetaFormNombre))
        {
            MensajePanelTarjetas = "Ingresá el nombre de la tarjeta o billetera.";
            return;
        }

        if (!decimal.TryParse(TarjetaFormDescuento.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var desc) || desc < 0m || desc > 100m)
        {
            MensajePanelTarjetas = "El descuento debe estar entre 0 y 100.";
            return;
        }

        var req = new GuardarTarjetaRequest(
            TarjetaFormMedioPago.Id,
            TarjetaFormNombre.Trim(),
            desc,
            string.IsNullOrWhiteSpace(TarjetaFormDias) ? "TODOS" : TarjetaFormDias.Trim().ToUpperInvariant(),
            TarjetaFormActiva
        );

        var (ok, msg) = await _api.GuardarTarjetaAsync(TarjetaEditId, req);
        MensajePanelTarjetas = msg;
        if (ok)
        {
            NuevaTarjeta();
            await CargarTarjetasAdminAsync();
            await CargarTarjetasPosAsync();
        }
    }

    [RelayCommand]
    private async Task DesactivarTarjetaAsync(TarjetaSubmedioDto? item)
    {
        if (!EsAdmin || item is null) return;
        if (await _api.DesactivarTarjetaAsync(item.Id))
        {
            MensajePanelTarjetas = $"Se desactivó {item.Nombre}.";
            await CargarTarjetasAdminAsync();
            await CargarTarjetasPosAsync();
        }
    }

    [RelayCommand]
    private async Task CargarResumenTarjetasAsync()
    {
        if (!EsAdmin) return;
        var res = await _api.ObtenerResumenTarjetasAsync(ResumenTarjetasDesde, ResumenTarjetasHasta);
        ResumenTarjetasDetalle.Clear();
        if (res is null)
        {
            ResumenTarjetasTotalOps = 0;
            ResumenTarjetasMontoTotal = 0m;
            return;
        }

        ResumenTarjetasTotalOps = res.TotalOperaciones;
        ResumenTarjetasMontoTotal = res.MontoTotal;
        foreach (var item in res.Detalle)
            ResumenTarjetasDetalle.Add(item);
    }
}
