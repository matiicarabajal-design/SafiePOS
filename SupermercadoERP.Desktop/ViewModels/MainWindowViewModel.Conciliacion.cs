using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<ConciliacionPagoDto> Conciliaciones { get; } = new();
    public ObservableCollection<string> MediosPagoConciliacion { get; } = new()
    {
        "DEBITO", "CREDITO", "QR", "TRANSFERENCIA"
    };

    [ObservableProperty]
    private string _conciliacionFechaTexto = DateTime.Today.ToString("yyyy-MM-dd");

    [ObservableProperty]
    private string _conciliacionMedioSeleccionado = "DEBITO";

    [ObservableProperty]
    private string _conciliacionLoteTexto = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConciliacionDiferenciaPreviewTexto))]
    private string _conciliacionMontoSistemaTexto = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConciliacionDiferenciaPreviewTexto))]
    private string _conciliacionMontoLiquidadoTexto = "0";

    [ObservableProperty]
    private string _conciliacionObservacionesTexto = string.Empty;

    [ObservableProperty]
    private string _mensajeConciliacion = string.Empty;

    public string ConciliacionDiferenciaPreviewTexto
    {
        get
        {
            if (TryParseDecimal(ConciliacionMontoSistemaTexto, out var ms) &&
                TryParseDecimal(ConciliacionMontoLiquidadoTexto, out var ml))
            {
                var diff = ml - ms;
                return diff == 0m ? "$ 0,00 (Conciliado)" : $"{diff:+$ #,##0.00;-$ #,##0.00;$ 0.00}";
            }
            return "-";
        }
    }

    [RelayCommand]
    private async Task CargarConciliacionesAsync()
    {
        if (!EsAdmin) return;
        var lista = await _api.ObtenerConciliacionesAsync(50);
        Conciliaciones.Clear();
        foreach (var item in lista)
            Conciliaciones.Add(item);
    }

    [RelayCommand]
    private async Task RegistrarConciliacionAsync()
    {
        MensajeConciliacion = string.Empty;

        if (!DateOnly.TryParseExact(ConciliacionFechaTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha))
        {
            MensajeConciliacion = "Fecha inválida (usá AAAA-MM-DD).";
            return;
        }
        if (!TryParseDecimal(ConciliacionMontoSistemaTexto, out var montoSistema) || montoSistema < 0m)
        {
            MensajeConciliacion = "Ingresá un monto de sistema válido.";
            return;
        }
        if (!TryParseDecimal(ConciliacionMontoLiquidadoTexto, out var montoLiquidado) || montoLiquidado < 0m)
        {
            MensajeConciliacion = "Ingresá un monto liquidado válido.";
            return;
        }

        var lote = string.IsNullOrWhiteSpace(ConciliacionLoteTexto) ? null : ConciliacionLoteTexto.Trim();
        var obs = string.IsNullOrWhiteSpace(ConciliacionObservacionesTexto) ? null : ConciliacionObservacionesTexto.Trim();

        var req = new RegistrarConciliacionRequest(
            Fecha: fecha,
            MedioPago: ConciliacionMedioSeleccionado,
            LoteTerminal: lote,
            MontoSistema: montoSistema,
            MontoLiquidado: montoLiquidado,
            Observaciones: obs
        );

        var (ok, error) = await _api.RegistrarConciliacionAsync(req);
        if (!ok)
        {
            MensajeConciliacion = $"Error al registrar conciliación: {error}";
            return;
        }

        ConciliacionLoteTexto = string.Empty;
        ConciliacionMontoSistemaTexto = "0";
        ConciliacionMontoLiquidadoTexto = "0";
        ConciliacionObservacionesTexto = string.Empty;
        MensajeConciliacion = "Conciliación registrada correctamente.";
        await CargarConciliacionesAsync();
    }
}
