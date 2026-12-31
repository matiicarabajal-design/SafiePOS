using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public string TextoUsuarioPinActual => string.IsNullOrWhiteSpace(UsuarioLogueado)
        ? "PIN personal del usuario actual (ADMIN / SUPERVISOR)."
        : $"Usuario actual: {UsuarioLogueado} — Este PIN es personal e identifica tus autorizaciones en la auditoría.";
    [ObservableProperty]
    private string _nuevoPinSupervisor = string.Empty;

    [ObservableProperty]
    private string _confirmarPinSupervisor = string.Empty;

    [ObservableProperty]
    private string _mensajePinSupervisor = string.Empty;

    // Modal de autorización de supervisor
    [ObservableProperty]
    private bool _mostrarModalPinSupervisor;

    [ObservableProperty]
    private string _motivoAutorizacionSupervisor = string.Empty;

    [ObservableProperty]
    private string _pinAutorizacionTexto = string.Empty;

    [ObservableProperty]
    private string _errorAutorizacionSupervisor = string.Empty;

    private Func<Task>? _accionPendienteSupervisor;

    [RelayCommand]
    private async Task GuardarPinSupervisorAsync()
    {
        MensajePinSupervisor = string.Empty;
        if (!PuedeGestionOperativa) return;

        var pin = NuevoPinSupervisor.Trim();
        var conf = ConfirmarPinSupervisor.Trim();

        if (pin.Length < 4 || pin.Length > 10 || !pin.All(char.IsDigit))
        {
            MensajePinSupervisor = "El PIN debe tener entre 4 y 10 dígitos numéricos.";
            return;
        }
        if (pin != conf)
        {
            MensajePinSupervisor = "Los PIN ingresados no coinciden.";
            return;
        }

        var (ok, mensaje) = await _api.ConfigurarPinSupervisorAsync(pin);
        MensajePinSupervisor = ok ? mensaje : $"Error: {mensaje}";
        MostrarToast(ok ? "PIN de supervisor" : "Error de seguridad", mensaje, ok ? ToastTipo.Exito : ToastTipo.Error);
        if (ok)
        {
            NuevoPinSupervisor = string.Empty;
            ConfirmarPinSupervisor = string.Empty;
        }
    }

    public void SolicitarAutorizacionSupervisor(string motivo, Func<Task> accionAutorizada)
    {
        if (EsAdmin || EsSupervisor)
        {
            _ = accionAutorizada();
            return;
        }

        _accionPendienteSupervisor = accionAutorizada;
        MotivoAutorizacionSupervisor = motivo;
        PinAutorizacionTexto = string.Empty;
        ErrorAutorizacionSupervisor = string.Empty;
        MostrarModalPinSupervisor = true;
    }

    [RelayCommand]
    private void CancelarAutorizacionSupervisor()
    {
        MostrarModalPinSupervisor = false;
        PinAutorizacionTexto = string.Empty;
        ErrorAutorizacionSupervisor = string.Empty;
        _accionPendienteSupervisor = null;
    }

    [RelayCommand]
    private async Task ConfirmarAutorizacionSupervisorAsync()
    {
        ErrorAutorizacionSupervisor = string.Empty;
        if (string.IsNullOrWhiteSpace(PinAutorizacionTexto))
        {
            ErrorAutorizacionSupervisor = "Ingresá el PIN de supervisor.";
            return;
        }

        var (autorizado, mensaje) = await _api.AutorizarSupervisorAsync(
            PinAutorizacionTexto.Trim(),
            MotivoAutorizacionSupervisor,
            terminalNombre: _terminal.Nombre,
            numeroCaja: _terminal.NumeroCaja,
            cajaId: CajaActual?.Id);

        if (!autorizado)
        {
            ErrorAutorizacionSupervisor = mensaje;
            return;
        }

        MostrarToast("Autorización aprobada", mensaje, ToastTipo.Exito);

        var accion = _accionPendienteSupervisor;
        MostrarModalPinSupervisor = false;
        PinAutorizacionTexto = string.Empty;
        _accionPendienteSupervisor = null;

        if (accion is not null)
        {
            try
            {
                await accion();
            }
            finally
            {
                _api.LimpiarSupervisorToken();
            }
        }
    }
}
