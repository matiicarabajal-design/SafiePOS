using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<ContingenciaFiscalItemDto> ContingenciaFiscalItems { get; } = new();

    [ObservableProperty]
    private string _mensajeContingenciaFiscal = string.Empty;

    [RelayCommand]
    private async Task CargarContingenciaFiscalAsync()
    {
        MensajeContingenciaFiscal = string.Empty;
        var lista = await _api.ObtenerContingenciaFiscalAsync(50);
        ContingenciaFiscalItems.Clear();
        foreach (var item in lista)
            ContingenciaFiscalItems.Add(item);

        var pendientes = 0;
        foreach (var item in lista)
            if (item.Estado == "PENDIENTE") pendientes++;

        MensajeContingenciaFiscal = pendientes == 0
            ? "Sin comprobantes pendientes en contingencia."
            : $"{pendientes} comprobante(s) pendiente(s) de envío a ARCA (reintento automático cada 5 min).";
    }

    [RelayCommand]
    private async Task ReintentarContingenciaFiscalAsync()
    {
        MensajeContingenciaFiscal = "Reintentando envío de comprobantes pendientes a ARCA...";
        var (ok, mensaje) = await _api.ReintentarContingenciaFiscalAsync();
        MensajeContingenciaFiscal = ok ? mensaje : $"Error: {mensaje}";
        MostrarToast(ok ? "Contingencia ARCA" : "Error ARCA", mensaje, ok ? ToastTipo.Exito : ToastTipo.Advertencia);
        await CargarContingenciaFiscalAsync();
    }
}
