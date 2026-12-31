using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Application.Cajas;

namespace SupermercadoERP.Desktop.ViewModels;

public record MonitorCajaCardItem(
    long SucursalId,
    short NumeroCaja,
    string Nombre,
    string EstadoMonitor,
    long? CajaAbiertaId,
    string? UsuarioActual,
    int ItemsEnCarrito,
    int TicketsTurno,
    int VentasOfflinePendientes,
    string DetalleEstado,
    decimal EfectivoActual = 0m,
    bool AlertaRetiroEfectivo = false,
    decimal TopeEfectivoConfigurado = 0m
)
{
    public bool TieneCajaAbierta => CajaAbiertaId.HasValue;
    public bool TieneOfflinePendiente => VentasOfflinePendientes > 0;
    public string TextoAlertaRetiro => AlertaRetiroEfectivo
        ? $"⚠ Retiro sugerido · Efectivo en cajón: $ {EfectivoActual:N2}"
        : string.Empty;

    public string EtiquetaEstado => EstadoMonitor switch
    {
        "ACTIVA" => "ACTIVA",
        "LIBRE" => "LIBRE",
        "PARADA" => "PARADA",
        "SIN_CONEXION" => "SIN CONEXIÓN",
        _ => "CERRADA"
    };

    public string BadgeBgHex => EstadoMonitor switch
    {
        "ACTIVA" => "#0B3B38",
        "LIBRE" => "#0B2C3B",
        "PARADA" => "#3D2207",
        "SIN_CONEXION" => "#3E1014",
        _ => "#1E293B"
    };

    public string BadgeFgHex => EstadoMonitor switch
    {
        "ACTIVA" => "#5EEAD4",
        "LIBRE" => "#67E8F9",
        "PARADA" => "#FCD34D",
        "SIN_CONEXION" => "#FCA5A5",
        _ => "#94A3B8"
    };

    public string BordeHex => EstadoMonitor == "SIN_CONEXION"
        ? "#DC2626"
        : (AlertaRetiroEfectivo ? "#F59E0B" : EstadoMonitor switch
        {
            "ACTIVA" => "#14B8A6",
            "LIBRE" => "#0E7490",
            "PARADA" => "#D97706",
            _ => "#334155"
        });

    public string CajeroTexto => string.IsNullOrWhiteSpace(UsuarioActual)
        ? "Sin operador"
        : $"Operador: {UsuarioActual}";

    public string TurnoTexto => TieneCajaAbierta
        ? $"Turno #{CajaAbiertaId} · {TicketsTurno} ticket(s)"
        : "Sin turno activo";
}

public partial class MainWindowViewModel
{
    private volatile bool _huboActividadPosDesdeHeartbeat;

    public ObservableCollection<MonitorCajaCardItem> MonitorCajas { get; } = new();
    public bool HayCajasEnMonitor => MonitorCajas.Count > 0;

    [ObservableProperty]
    private string _monitorCajasResumenTexto = "Sin terminales reportando todavía";

    private void MarcarActividadPos()
    {
        _huboActividadPosDesdeHeartbeat = true;
    }

    private async Task EnviarHeartbeatMonitorAsync(CancellationToken ct = default)
    {
        if (!EstaAutenticado || SinConexionServidor) return;

        var huboAct = _huboActividadPosDesdeHeartbeat;
        var req = new HeartbeatTerminalRequestDto(
            SucursalId: _terminal.SucursalId,
            NumeroCaja: _terminal.NumeroCaja,
            Nombre: _terminal.Nombre,
            CajaId: HayCajaAbierta ? CajaActual?.Id : null,
            EnVistaPos: MostrarVistaPos,
            ItemsEnCarrito: Carrito.Count,
            VentasOfflinePendientes: CantidadVentasOfflinePendientes,
            HuboActividadReciente: huboAct);

        var ok = await _api.EnviarHeartbeatTerminalAsync(req, ct);
        if (ok && huboAct)
            _huboActividadPosDesdeHeartbeat = false;
    }

    [RelayCommand]
    private async Task CargarMonitorCajasAsync()
    {
        await CargarMonitorCajasInternoAsync(CancellationToken.None);
    }

    private async Task CargarMonitorCajasInternoAsync(CancellationToken ct)
    {
        if (!EstaAutenticado || !PuedeGestionOperativa || SinConexionServidor) return;

        var lista = await _api.ObtenerMonitorCajasAsync(_terminal.SucursalId, ct);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            MonitorCajas.Clear();
            foreach (var c in lista)
            {
                MonitorCajas.Add(new MonitorCajaCardItem(
                    c.SucursalId,
                    c.NumeroCaja,
                    c.Nombre,
                    c.EstadoMonitor,
                    c.CajaAbiertaId,
                    c.UsuarioActual,
                    c.ItemsEnCarrito,
                    c.TicketsTurno,
                    c.VentasOfflinePendientes,
                    c.DetalleEstado,
                    c.EfectivoActual,
                    c.AlertaRetiroEfectivo,
                    c.TopeEfectivoConfigurado));
            }

            OnPropertyChanged(nameof(HayCajasEnMonitor));
            if (MonitorCajas.Count == 0)
            {
                MonitorCajasResumenTexto = "Sin terminales registradas todavía";
            }
            else
            {
                var act = MonitorCajas.Count(x => x.EstadoMonitor == "ACTIVA");
                var lib = MonitorCajas.Count(x => x.EstadoMonitor == "LIBRE");
                var par = MonitorCajas.Count(x => x.EstadoMonitor == "PARADA");
                var off = MonitorCajas.Count(x => x.EstadoMonitor == "SIN_CONEXION");
                var cer = MonitorCajas.Count(x => x.EstadoMonitor == "CERRADA");
                var ret = MonitorCajas.Count(x => x.AlertaRetiroEfectivo);
                var sufijoRetiro = ret > 0 ? $" · ⚠ {ret} retiro sugerido" : string.Empty;
                MonitorCajasResumenTexto =
                    $"{MonitorCajas.Count} caja(s) · {act} activa(s) · {lib} libre(s) · {par} parada(s) · {off} sin señal · {cer} cerrada(s){sufijoRetiro}";
            }
        });
    }

    [RelayCommand]
    private async Task InspeccionarCajaDesdeMonitorAsync(MonitorCajaCardItem? item)
    {
        if (item is null || !PuedeGestionOperativa) return;
        await AlternarPanelCajaAsync();
        if (item.CajaAbiertaId.HasValue)
            await CargarArqueoPorIdAsync(item.CajaAbiertaId.Value);
    }

    [RelayCommand]
    private async Task OcultarTerminalMonitorAsync(MonitorCajaCardItem? item)
    {
        if (item is null || !EsAdmin) return;
        var ok = await _api.DesactivarTerminalMonitorAsync(item.SucursalId, item.NumeroCaja);
        if (ok)
        {
            MostrarToast("Monitor de Cajas", $"Terminal '{item.Nombre}' ocultada del monitor.", ToastTipo.Info);
            await CargarMonitorCajasAsync();
        }
    }
}
