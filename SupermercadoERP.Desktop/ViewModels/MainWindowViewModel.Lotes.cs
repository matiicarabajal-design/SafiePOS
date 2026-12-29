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
    public ObservableCollection<LotePorVencerDto> LotesPorVencer { get; } = new();
    public ObservableCollection<int> OpcionesDiasVencimiento { get; } = new() { 15, 30, 60, 90, 365 };

    [ObservableProperty]
    private int _diasVencimientoSeleccionado = 30;

    [ObservableProperty]
    private ProductoDto? _loteProductoSeleccionado;

    [ObservableProperty]
    private string _loteNumeroTexto = string.Empty;

    [ObservableProperty]
    private string _loteFechaVencimientoTexto = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd");

    [ObservableProperty]
    private string _loteCantidadTexto = "1";

    [ObservableProperty]
    private string _loteObservacionesTexto = string.Empty;

    [ObservableProperty]
    private string _mensajeLotes = string.Empty;

    partial void OnDiasVencimientoSeleccionadoChanged(int value)
    {
        _ = CargarLotesPorVencerAsync();
    }

    [RelayCommand]
    private async Task CargarLotesPorVencerAsync()
    {
        await SincronizarAlertaVencimientosAsync();
        var lista = await _api.ObtenerLotesPorVencerAsync(DiasVencimientoSeleccionado);
        LotesPorVencer.Clear();
        foreach (var l in lista)
            LotesPorVencer.Add(l);
        ActualizarResumenAlertaVencimientos();

        LoteProductoSeleccionado ??= Productos.FirstOrDefault();
    }

    [RelayCommand]
    private async Task CrearLoteAsync()
    {
        MensajeLotes = string.Empty;
        if (LoteProductoSeleccionado is null)
        {
            MensajeLotes = "Seleccioná un producto.";
            return;
        }
        if (string.IsNullOrWhiteSpace(LoteNumeroTexto))
        {
            MensajeLotes = "Ingresá el número de lote.";
            return;
        }
        if (!DateOnly.TryParseExact(LoteFechaVencimientoTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fechaVto))
        {
            MensajeLotes = "Fecha de vencimiento inválida (usá AAAA-MM-DD).";
            return;
        }
        if (!TryParseDecimal(LoteCantidadTexto, out var cantidad) || cantidad <= 0)
        {
            MensajeLotes = "Ingresá una cantidad mayor a 0.";
            return;
        }

        var obs = string.IsNullOrWhiteSpace(LoteObservacionesTexto) ? null : LoteObservacionesTexto.Trim();
        var req = new CrearLoteRequest(
            ProductoId: LoteProductoSeleccionado.Id,
            NumeroLote: LoteNumeroTexto.Trim(),
            FechaVencimiento: fechaVto,
            CantidadActual: cantidad,
            Observaciones: obs
        );

        var (ok, error) = await _api.CrearLoteAsync(req);
        if (!ok)
        {
            MensajeLotes = $"Error al registrar lote: {error}";
            return;
        }

        LoteNumeroTexto = string.Empty;
        LoteObservacionesTexto = string.Empty;
        MensajeLotes = "Lote registrado correctamente.";
        await CargarLotesPorVencerAsync();
    }

    [RelayCommand]
    private async Task DesactivarLoteAsync(LotePorVencerDto? lote)
    {
        if (lote is null) return;
        var (ok, error) = await _api.DesactivarLoteAsync(lote.Id);
        if (!ok)
        {
            MensajeLotes = $"No se pudo dar de baja el lote: {error}";
            return;
        }

        MensajeLotes = $"Lote '{lote.NumeroLote}' dado de baja.";
        await CargarLotesPorVencerAsync();
    }
}
