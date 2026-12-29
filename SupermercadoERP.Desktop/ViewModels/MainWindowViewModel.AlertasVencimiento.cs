using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private bool _alertaVencimientoCargada;

    [ObservableProperty]
    private string _diasAlertaVencimientoTexto = "30";

    [ObservableProperty]
    private bool _hayAlertaVencimientos;

    [ObservableProperty]
    private string _textoAlertaVencimientos = string.Empty;

    [ObservableProperty]
    private string _mensajeConfigAlertaVencimiento = string.Empty;

    private async Task SincronizarAlertaVencimientosAsync()
    {
        if (!_alertaVencimientoCargada)
        {
            var dias = await _api.ObtenerDiasAlertaVencimientoAsync();
            _alertaVencimientoCargada = true;
            DiasAlertaVencimientoTexto = dias.ToString();
            DiasVencimientoSeleccionado = dias;
        }
    }

    private void ActualizarResumenAlertaVencimientos()
    {
        var total = LotesPorVencer.Count;
        if (total == 0)
        {
            HayAlertaVencimientos = false;
            TextoAlertaVencimientos = string.Empty;
            return;
        }

        var vencidos = LotesPorVencer.Count(l => l.Vencido);
        var porVencer = total - vencidos;
        HayAlertaVencimientos = true;
        TextoAlertaVencimientos = vencidos > 0
            ? $"Vencimientos: {vencidos} vencido(s), {porVencer} por vencer"
            : $"Vencimientos: {porVencer} lote(s) por vencer";
    }

    [RelayCommand]
    private async Task GuardarDiasAlertaVencimientoAsync()
    {
        MensajeConfigAlertaVencimiento = string.Empty;
        if (!PuedeGestionOperativa) return;

        if (!int.TryParse(DiasAlertaVencimientoTexto.Trim(), out var dias) || dias < 1 || dias > 365)
        {
            MensajeConfigAlertaVencimiento = "Ingresá un número de días entre 1 y 365.";
            return;
        }

        var (ok, mensaje) = await _api.GuardarDiasAlertaVencimientoAsync(dias);
        MensajeConfigAlertaVencimiento = ok ? mensaje : $"Error: {mensaje}";
        MostrarToast(ok ? "Alerta actualizada" : "Error en alerta", mensaje, ok ? ToastTipo.Exito : ToastTipo.Error);
        if (ok)
        {
            DiasVencimientoSeleccionado = dias;
            await CargarLotesPorVencerAsync();
        }
    }
}
