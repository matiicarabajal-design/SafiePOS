using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private CancellationTokenSource? _healthMonitorCts;
    private LoginResponse? _loginPendienteCambioPassword;

    // --- Estado de conexión con el servidor ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SinConexionServidor))]
    [NotifyPropertyChangedFor(nameof(EstadoConexionTexto))]
    private bool _servidorConectado = true;

    [ObservableProperty]
    private string _detalleErrorConexion = string.Empty;

    public bool SinConexionServidor => !ServidorConectado;
    public string EstadoConexionTexto => ServidorConectado
        ? (IpcTransport.EsIpc(_terminal.ApiUrl) ? "Local · En línea" : "Servidor · En línea")
        : "SIN CONEXIÓN";

    // --- Protección de venta en curso ante corte de red ---
    [ObservableProperty]
    private bool _hayCobroPendienteReintento;

    [ObservableProperty]
    private string _mensajeCobroPendiente = string.Empty;

    // --- Cambio obligatorio de contraseña por usuario ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MostrarLogin))]
    private bool _requiereCambioPassword;

    [ObservableProperty] private string _cambioPwdActual = string.Empty;
    [ObservableProperty] private string _cambioPwdNueva = string.Empty;
    [ObservableProperty] private string _cambioPwdConfirmar = string.Empty;
    [ObservableProperty] private string _mensajeCambioPassword = string.Empty;

    private void IniciarMonitorConexion()
    {
        _healthMonitorCts?.Cancel();
        _healthMonitorCts = new CancellationTokenSource();
        var ct = _healthMonitorCts.Token;

        _ = Task.Run(async () =>
        {
            // Pequeña espera inicial para no competir con el arranque de la ventana
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); }
            catch (OperationCanceledException) { return; }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _api.VerificarSaludAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // VerificarSaludAsync ya notifica la desconexión
                }

                var intervalo = ServidorConectado
                    ? TimeSpan.FromSeconds(10)
                    : TimeSpan.FromSeconds(4);

                try { await Task.Delay(intervalo, ct); }
                catch (OperationCanceledException) { return; }
            }
        }, ct);
    }

    private void ActualizarEstadoConexionDesdeApi(bool conectado, string? detalle)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var estabaDesconectado = !ServidorConectado;
            ServidorConectado = conectado;
            DetalleErrorConexion = conectado
                ? string.Empty
                : (string.IsNullOrWhiteSpace(detalle)
                    ? $"No se puede contactar al servidor ({_terminal.ApiUrl})."
                    : detalle);

            if (conectado && estabaDesconectado && EstaAutenticado)
            {
                MostrarToast(
                    "Conexión restablecida",
                    HayCobroPendienteReintento
                        ? "Volvió la conexión con el servidor. Presioná 'Reintentar cobro' para completar la venta sin duplicarla."
                        : "Se restableció la conexión con el servidor.",
                    ToastTipo.Exito);
            }
        });
    }

    [RelayCommand]
    private async Task ReintentarConexionAsync()
    {
        var (ok, err) = await _api.VerificarSaludAsync();
        if (ok)
        {
            MostrarToast("Conexión OK", "Conectado con el servidor.", ToastTipo.Exito);
            if (EstaAutenticado)
            {
                await ActualizarEstadoCajaAsync();
            }
        }
        else
        {
            DetalleErrorConexion = err ?? $"No se puede contactar al servidor ({_terminal.ApiUrl}).";
            MostrarError(DetalleErrorConexion);
        }
    }

    [RelayCommand]
    private async Task ReintentarCobroPendienteAsync()
    {
        if (!HayCobroPendienteReintento || EstaCobrando)
            return;

        await CobrarAsync();
    }

    [RelayCommand]
    private void LimpiarCobroPendienteManual()
    {
        if (!HayCobroPendienteReintento) return;
        HayCobroPendienteReintento = false;
        MensajeCobroPendiente = string.Empty;
        _ventaIdempotencyKey = null;
        GuardarEstadoPosLocal();
        MostrarToast("Aviso", "Se liberó el bloqueo de reintento. Verificá en el historial de Ventas antes de volver a cobrar.", ToastTipo.Advertencia);
    }

    [RelayCommand]
    private async Task ConfirmarCambioPasswordObligatorioAsync()
    {
        MensajeCambioPassword = string.Empty;

        if (string.IsNullOrWhiteSpace(CambioPwdActual))
        {
            MensajeCambioPassword = "Ingresá tu contraseña actual.";
            return;
        }

        var (valida, err) = PasswordPolicyHelper.Validar(CambioPwdNueva);
        if (!valida)
        {
            MensajeCambioPassword = err!;
            return;
        }

        if (CambioPwdNueva != CambioPwdConfirmar)
        {
            MensajeCambioPassword = "La confirmación no coincide con la nueva contraseña.";
            return;
        }

        if (string.Equals(CambioPwdActual, CambioPwdNueva, StringComparison.Ordinal))
        {
            MensajeCambioPassword = "La nueva contraseña debe ser diferente a la actual.";
            return;
        }

        var (ok, error) = await _api.CambiarMiPasswordAsync(CambioPwdActual, CambioPwdNueva);
        if (!ok)
        {
            MensajeCambioPassword = error ?? "No se pudo actualizar la contraseña.";
            return;
        }

        var pendiente = _loginPendienteCambioPassword;
        _loginPendienteCambioPassword = null;
        CambioPwdActual = string.Empty;
        CambioPwdNueva = string.Empty;
        CambioPwdConfirmar = string.Empty;
        MensajeCambioPassword = string.Empty;
        RequiereCambioPassword = false;

        if (pendiente is not null)
        {
            await CompletarIngresoPostLoginAsync(pendiente);
            MostrarToast("Contraseña actualizada", "Tu nueva contraseña quedó guardada.", ToastTipo.Exito);
        }
    }

    [RelayCommand]
    private void CancelarCambioPasswordObligatorio()
    {
        _loginPendienteCambioPassword = null;
        CambioPwdActual = string.Empty;
        CambioPwdNueva = string.Empty;
        CambioPwdConfirmar = string.Empty;
        MensajeCambioPassword = string.Empty;
        RequiereCambioPassword = false;
        _api.LimpiarSesion();
    }
}
