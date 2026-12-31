using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Application.Offline;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private OfflineStoreService? _offlineStore;
    private readonly SemaphoreSlim _offlineSyncLock = new(1, 1);
    private DateTimeOffset _ultimaSyncCatalogoLocal = DateTimeOffset.MinValue;

    private OfflineStoreService OfflineStore => _offlineStore ??= new OfflineStoreService();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HayVentasOfflinePendientes))]
    [NotifyPropertyChangedFor(nameof(TextoBannerOffline))]
    private int _cantidadVentasOfflinePendientes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HayVentasOfflinePendientes))]
    [NotifyPropertyChangedFor(nameof(TextoBannerOffline))]
    private int _cantidadConflictosOffline;

    [ObservableProperty]
    private bool _sincronizandoColaOffline;

    public bool HayVentasOfflinePendientes => CantidadVentasOfflinePendientes > 0 || CantidadConflictosOffline > 0;

    public string TextoBannerOffline
    {
        get
        {
            if (CantidadVentasOfflinePendientes > 0 && CantidadConflictosOffline > 0)
                return $"COLA OFFLINE: {CantidadVentasOfflinePendientes} venta(s) pendiente(s) y {CantidadConflictosOffline} conflicto(s) de caja";
            if (CantidadVentasOfflinePendientes > 0)
                return $"COLA OFFLINE: {CantidadVentasOfflinePendientes} venta(s) guardada(s) localmente esperando sincronizar";
            if (CantidadConflictosOffline > 0)
                return $"CONCILIACIÓN OFFLINE: {CantidadConflictosOffline} venta(s) con conflicto (caja cerrada durante el corte)";
            return string.Empty;
        }
    }

    private void ActualizarContadoresOffline()
    {
        try
        {
            var (pend, conf) = OfflineStore.ContarPendientesYConflictos();
            CantidadVentasOfflinePendientes = pend;
            CantidadConflictosOffline = conf;
        }
        catch
        {
            // No bloquear el POS si falla la lectura local
        }
    }

    private void GuardarSnapshotSesionOfflineSiCorresponde()
    {
        try
        {
            if (EstaAutenticado && HayCajaAbierta && !CajaPerteneceAOtroUsuario && CajaActual is not null && _api.UsuarioId > 0)
            {
                var rol = EsAdmin ? "ADMIN" : (EsSupervisor ? "SUPERVISOR" : "CAJERO");
                OfflineStore.GuardarSesionActiva(
                    _api.UsuarioId,
                    UsuarioLogueado,
                    rol,
                    CajaActual.Id,
                    _terminal.SucursalId,
                    _terminal.NumeroCaja);
            }
        }
        catch
        {
            // Silencioso
        }
    }

    private async Task SincronizarCatalogoOfflineAsync(bool forzar = false)
    {
        if (!EstaAutenticado || SinConexionServidor) return;
        if (!forzar && (DateTimeOffset.UtcNow - _ultimaSyncCatalogoLocal) < TimeSpan.FromMinutes(5))
            return;

        try
        {
            var desde = OfflineStore.ObtenerUltimaSyncCatalogoUtc();
            var sync = await _api.ObtenerSyncCatalogoAsync(desde);
            if (sync is not null)
            {
                OfflineStore.GuardarCatalogoDelta(sync);
                _ultimaSyncCatalogoLocal = DateTimeOffset.UtcNow;
            }
            GuardarSnapshotSesionOfflineSiCorresponde();
        }
        catch
        {
            // Silencioso en background
        }
    }

    private async Task<bool> IntentarRegistrarVentaOfflineAsync(
        List<VentaItemRequest> items,
        decimal subtotal,
        decimal descuento,
        decimal total,
        List<VentaPagoRequest> pagos,
        string resumenMedio)
    {
        if (pagos.Any(p => p.MedioPagoId == 6))
        {
            MostrarError("Modo offline: no se permiten cobros en Cuenta Corriente (fiado) sin conexión al servidor.");
            return false;
        }

        var pctDesc = subtotal > 0m ? (descuento / subtotal) * 100m : 0m;
        if (!EsAdmin && !EsSupervisor && pctDesc > 10m)
        {
            MostrarError("Modo offline: los descuentos mayores al 10% requieren reconexión con el servidor.");
            return false;
        }

        var snap = OfflineStore.ObtenerSesionValida();
        var cajaId = CajaActual?.Id ?? snap?.CajaIdAbierta ?? 0;
        var uid = _api.UsuarioId > 0 ? _api.UsuarioId : (snap?.UsuarioId ?? 0);
        if (cajaId <= 0 || uid <= 0)
        {
            MostrarError("Modo offline requiere haber iniciado sesión y abierto la caja antes del corte de red.");
            return false;
        }

        var key = _ventaIdempotencyKey ?? Guid.NewGuid();
        var ahoraLocal = DateTimeOffset.Now;

        var dtoApp = new RegistrarVentaDto(
            SucursalId: _terminal.SucursalId,
            CajaId: cajaId,
            UsuarioId: uid,
            IdempotencyKey: key,
            Descuento: descuento,
            Items: items.Select(i => new RegistrarVentaItemDto(i.ProductoId, i.Cantidad, i.PrecioUnitario, i.CostoUnitario, i.IvaPorcentaje, i.Descuento)).ToList(),
            Pagos: pagos.Select(p => new RegistrarVentaPagoDto(p.MedioPagoId, p.Monto, p.Referencia, p.TarjetaId)).ToList(),
            ClienteId: ClientePosSeleccionado?.Id > 0 ? ClientePosSeleccionado.Id : null);

        var reqOffline = new SincronizarVentaOfflineRequestDto(
            Venta: dtoApp,
            TerminalNombre: _terminal.Nombre,
            FechaHoraLocal: ahoraLocal);

        var seq = OfflineStore.EncolarVentaOffline(key, reqOffline, total, resumenMedio);
        ActualizarContadoresOffline();

        var lineasTicket = Carrito
            .Select(c => (c.Descripcion, c.Cantidad, c.PrecioUnitario, c.Descuento, c.Subtotal))
            .ToList();

        var ticketTexto = TicketService.ConstruirTextoComprobanteProvisorioOffline(
            secuenciaLocal: seq,
            idempotencyKey: key,
            fechaLocal: ahoraLocal,
            terminalNombre: _terminal.Nombre,
            cajero: UsuarioLogueado,
            lineas: lineasTicket,
            subtotal: subtotal,
            descuento: descuento,
            total: total,
            resumenMedio: resumenMedio,
            vuelto: Vuelto,
            ancho: _terminal.AnchoTicketChars);

        var abrirCajon = _terminal.AbrirCajonAlCobrar && pagos.Any(p => p.MedioPagoId == 1);
        if (ImprimirTicketAlCobrar)
            _ = EscPosPrinterService.ImprimirTicketAsync(_terminal, ticketTexto, abrirCajon);
        else if (abrirCajon)
            _ = EscPosPrinterService.AbrirCajonAsync(_terminal);

        _ventaIdempotencyKey = null;
        HayCobroPendienteReintento = false;
        MensajeCobroPendiente = string.Empty;
        Carrito.Clear();
        PagosCombinados.Clear();
        DescuentoTexto = "0";
        MontoPagoTexto = string.Empty;
        MontoRecibidoTexto = string.Empty;
        ClientePosSeleccionado = null;
        GuardarEstadoPosLocal();

        MostrarOk($"[MODO OFFLINE] Venta local #{seq} guardada (${total:N2} · {resumenMedio}). Se sincronizará automáticamente al volver la red.");
        MostrarToast("Venta guardada offline", $"Ticket provisorio #{seq} en cola local ({CantidadVentasOfflinePendientes} pendiente/s).", ToastTipo.Advertencia);
        return true;
    }

    [RelayCommand]
    private async Task SincronizarColaOfflineAsync()
    {
        if (!EstaAutenticado || SinConexionServidor) return;
        if (!await _offlineSyncLock.WaitAsync(0)) return;

        SincronizandoColaOffline = true;
        try
        {
            var pendientes = OfflineStore.ObtenerPendientesFifo();
            if (pendientes.Count == 0)
            {
                ActualizarContadoresOffline();
                return;
            }

            var sincronizadas = 0;
            var conflictos = 0;

            foreach (var item in pendientes)
            {
                SincronizarVentaOfflineRequestDto? req;
                try
                {
                    req = JsonSerializer.Deserialize<SincronizarVentaOfflineRequestDto>(
                        item.PayloadJson,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (Exception ex)
                {
                    OfflineStore.MarcarConflicto(item.IdempotencyKey, $"Payload local inválido: {ex.Message}");
                    conflictos++;
                    continue;
                }

                if (req is null) continue;

                var (conectado, data, err) = await _api.SincronizarVentaOfflineAsync(req);
                if (!conectado)
                {
                    OfflineStore.RegistrarErrorIntento(item.IdempotencyKey, err ?? "Sin conexión");
                    break; // Reintentar al volver la red
                }

                if (data is null)
                {
                    OfflineStore.RegistrarErrorIntento(item.IdempotencyKey, err ?? "Error servidor");
                    continue;
                }

                if (data.Estado == "SINCRONIZADA" || data.Estado == "YA_SINCRONIZADA")
                {
                    OfflineStore.MarcarSincronizada(item.IdempotencyKey, data.VentaId);
                    sincronizadas++;
                }
                else if (data.Estado == "CONFLICTO")
                {
                    OfflineStore.MarcarConflicto(item.IdempotencyKey, data.Mensaje);
                    conflictos++;
                }
            }

            ActualizarContadoresOffline();
            if (sincronizadas > 0 || conflictos > 0)
            {
                var resumen = conflictos > 0
                    ? $"Sincronizadas: {sincronizadas} · Conflictos: {conflictos} (revisar en servidor)."
                    : $"Se sincronizaron {sincronizadas} venta(s) offline correctamente.";
                MostrarToast("Sincronización offline", resumen, conflictos > 0 ? ToastTipo.Advertencia : ToastTipo.Exito);
                await ActualizarEstadoCajaAsync();
            }
        }
        finally
        {
            SincronizandoColaOffline = false;
            _offlineSyncLock.Release();
        }
    }
}
