using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public record TicketEnEsperaItemDto(
    long ProductoId,
    string Descripcion,
    decimal PrecioUnitario,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal Cantidad,
    string DescuentoTexto
);

public record TicketEnEsperaDto(
    int Numero,
    DateTime CreadoEn,
    List<TicketEnEsperaItemDto> Items,
    string DescuentoTexto,
    string TipoDescuento,
    decimal TotalEstimado,
    long? ClienteId,
    Action RestaurarCliente
)
{
    public string Titulo => $"#{Numero} · {CreadoEn:HH:mm} · {Items.Count} ítem(s)";
    public string TotalTexto => $"${TotalEstimado:N2}";
}

public partial class MainWindowViewModel
{
    private int _ultimoNumeroTicketEspera;
    private bool _restaurandoEstadoPos;

    public ObservableCollection<TicketEnEsperaDto> TicketsEnEspera { get; } = new();

    [ObservableProperty]
    private bool _mostrarTicketsEnEspera;

    public bool TieneTicketsEnEspera => TicketsEnEspera.Count > 0;
    public string TextoBotonEnEspera => $"En espera ({TicketsEnEspera.Count})";

    private void NotificarTicketsEnEspera()
    {
        OnPropertyChanged(nameof(TieneTicketsEnEspera));
        OnPropertyChanged(nameof(TextoBotonEnEspera));
    }

    private void GuardarEstadoPosLocal(bool forzarCobroPendiente = false)
    {
        if (_restaurandoEstadoPos || !EstaAutenticado)
            return;

        if (Carrito.Count == 0 && TicketsEnEspera.Count == 0)
        {
            PosStatePersistenceService.Limpiar();
            return;
        }

        var carritoPersistido = Carrito.Select(i => new PosItemPersistido(
            i.ProductoId,
            i.Descripcion,
            i.PrecioUnitario,
            i.CostoUnitario,
            i.IvaPorcentaje,
            i.Cantidad,
            i.DescuentoTexto
        )).ToList();

        var ticketsPersistidos = TicketsEnEspera.Select(t => new TicketEnEsperaPersistido(
            t.Numero,
            t.CreadoEn,
            t.Items.Select(i => new PosItemPersistido(
                i.ProductoId, i.Descripcion, i.PrecioUnitario, i.CostoUnitario,
                i.IvaPorcentaje, i.Cantidad, i.DescuentoTexto)).ToList(),
            t.DescuentoTexto,
            t.TipoDescuento,
            t.TotalEstimado,
            t.ClienteId
        )).ToList();

        var pagosPersistidos = PagosCombinados.Select(p => new PagoPosPersistido(
            p.MedioPagoId,
            p.MedioPagoNombre,
            p.Monto,
            p.TarjetaId,
            p.TarjetaNombre
        )).ToList();

        PosStatePersistenceService.Guardar(new PosEstadoPersistido(
            _ultimoNumeroTicketEspera,
            carritoPersistido,
            DescuentoTexto,
            TipoDescuentoSeleccionado,
            ClientePosSeleccionado?.Id,
            ticketsPersistidos,
            _ventaIdempotencyKey,
            HayCobroPendienteReintento || forzarCobroPendiente,
            pagosPersistidos,
            MontoRecibidoTexto,
            MedioPagoSeleccionado?.Id,
            TarjetaPosSeleccionada?.Id,
            ListaPrecioPosSeleccionada?.Id
        ));
    }

    private void RestaurarEstadoPosLocal()
    {
        var estado = PosStatePersistenceService.Cargar();
        if (estado is null) return;

        _restaurandoEstadoPos = true;
        try
        {
            _ultimoNumeroTicketEspera = Math.Max(_ultimoNumeroTicketEspera, estado.UltimoNumeroTicketEspera);

            TicketsEnEspera.Clear();
            foreach (var t in estado.TicketsEnEspera ?? new List<TicketEnEsperaPersistido>())
            {
                var cliId = t.ClienteId;
                TicketsEnEspera.Add(new TicketEnEsperaDto(
                    t.Numero,
                    t.CreadoEn,
                    t.Items.Select(i => new TicketEnEsperaItemDto(
                        i.ProductoId, i.Descripcion, i.PrecioUnitario, i.CostoUnitario,
                        i.IvaPorcentaje, i.Cantidad, i.DescuentoTexto)).ToList(),
                    t.DescuentoTexto,
                    t.TipoDescuento,
                    t.TotalEstimado,
                    cliId,
                    () =>
                    {
                        ClientePosSeleccionado = cliId.HasValue
                            ? ClientesPos.FirstOrDefault(c => c.Id == cliId.Value)
                            : null;
                    }
                ));
            }

            if (Carrito.Count == 0 && estado.CarritoActivo is { Count: > 0 })
            {
                foreach (var item in estado.CarritoActivo)
                {
                    Carrito.Add(new CartItemViewModel
                    {
                        ProductoId = item.ProductoId,
                        Descripcion = item.Descripcion,
                        PrecioUnitario = item.PrecioUnitario,
                        CostoUnitario = item.CostoUnitario,
                        IvaPorcentaje = item.IvaPorcentaje,
                        Cantidad = item.Cantidad,
                        DescuentoTexto = item.DescuentoTexto
                    });
                }

                TipoDescuentoSeleccionado = string.IsNullOrWhiteSpace(estado.TipoDescuento) ? "$" : estado.TipoDescuento;
                DescuentoTexto = string.IsNullOrWhiteSpace(estado.DescuentoTexto) ? "0" : estado.DescuentoTexto;
                MontoRecibidoTexto = estado.MontoRecibidoTexto ?? string.Empty;
                if (estado.ClienteId.HasValue)
                    ClientePosSeleccionado = ClientesPos.FirstOrDefault(c => c.Id == estado.ClienteId.Value);

                if (estado.ListaPrecioId.HasValue)
                {
                    var lp = ListasPrecios.FirstOrDefault(l => l.Id == estado.ListaPrecioId.Value);
                    if (lp is not null) ListaPrecioPosSeleccionada = lp;
                }

                if (estado.MedioPagoId.HasValue)
                {
                    var mp = MediosPago.FirstOrDefault(m => m.Id == estado.MedioPagoId.Value);
                    if (mp is not null) MedioPagoSeleccionado = mp;
                }

                if (estado.TarjetaId.HasValue)
                {
                    var tar = TarjetasDelMedioActual.FirstOrDefault(t => t.Id == estado.TarjetaId.Value);
                    if (tar is not null) TarjetaPosSeleccionada = tar;
                }

                PagosCombinados.Clear();
                foreach (var pago in estado.PagosCombinados ?? new List<PagoPosPersistido>())
                {
                    PagosCombinados.Add(new PagoPosItem(
                        pago.MedioPagoId,
                        pago.MedioPagoNombre,
                        pago.Monto,
                        pago.TarjetaId,
                        pago.TarjetaNombre));
                }

                _ventaIdempotencyKey = estado.VentaIdempotencyKey;
                HayCobroPendienteReintento = _ventaIdempotencyKey.HasValue;
                MensajeCobroPendiente = HayCobroPendienteReintento
                    ? "Se recuperó un cobro interrumpido por corte de conexión o cierre inesperado. El carrito, descuentos, cliente y pagos permanecen bloqueados hasta reintentar o verificar en el servidor."
                    : string.Empty;

                RecalcularTotal();
                MostrarToast(
                    HayCobroPendienteReintento ? "Cobro pendiente recuperado" : "Sesión recuperada",
                    HayCobroPendienteReintento
                        ? $"Se recuperó una venta en curso ({Carrito.Count} ítem(s)) con clave única para reintentar sin duplicar."
                        : $"Se recuperó el carrito pendiente ({Carrito.Count} ítem(s)) y {TicketsEnEspera.Count} ticket(s) en espera.",
                    HayCobroPendienteReintento ? ToastTipo.Advertencia : ToastTipo.Info);
            }
            else if (TicketsEnEspera.Count > 0)
            {
                MostrarToast("Tickets en espera",
                    $"Se recuperaron {TicketsEnEspera.Count} ticket(s) en espera de la sesión anterior.",
                    ToastTipo.Info);
            }

            NotificarTicketsEnEspera();
        }
        finally
        {
            _restaurandoEstadoPos = false;
        }
    }

    private TicketEnEsperaDto CrearSnapshotCarritoActual()
    {
        var items = Carrito.Select(i => new TicketEnEsperaItemDto(
            i.ProductoId,
            i.Descripcion,
            i.PrecioUnitario,
            i.CostoUnitario,
            i.IvaPorcentaje,
            i.Cantidad,
            i.DescuentoTexto
        )).ToList();

        var clienteActual = ClientePosSeleccionado;
        var clienteId = clienteActual?.Id;
        Action restaurarCliente = () => ClientePosSeleccionado = clienteActual
            ?? (clienteId.HasValue ? ClientesPos.FirstOrDefault(c => c.Id == clienteId.Value) : null);

        _ultimoNumeroTicketEspera++;
        return new TicketEnEsperaDto(
            Numero: _ultimoNumeroTicketEspera,
            CreadoEn: DateTime.Now,
            Items: items,
            DescuentoTexto: DescuentoTexto,
            TipoDescuento: TipoDescuentoSeleccionado,
            TotalEstimado: Math.Max(0m, Carrito.Sum(i => i.Subtotal) - (
                TryParseDecimal(DescuentoTexto, out var d) && d > 0
                    ? (TipoDescuentoSeleccionado == "%" ? Math.Round(Carrito.Sum(i => i.Subtotal) * (d / 100m), 2) : d)
                    : 0m)),
            ClienteId: clienteId,
            RestaurarCliente: restaurarCliente
        );
    }

    [RelayCommand]
    private void SuspenderVenta()
    {
        if (!ValidarPosEditable()) return;
        LimpiarMensaje();
        if (Carrito.Count == 0)
        {
            MostrarError("No hay productos en el carrito para suspender.");
            return;
        }

        var ticket = CrearSnapshotCarritoActual();
        TicketsEnEspera.Insert(0, ticket);

        Carrito.Clear();
        PagosCombinados.Clear();
        DescuentoTexto = "0";
        TipoDescuentoSeleccionado = "$";
        MontoPagoTexto = string.Empty;
        MontoRecibidoTexto = string.Empty;
        ClientePosSeleccionado = null;
        RecalcularTotal();

        NotificarTicketsEnEspera();
        GuardarEstadoPosLocal();
        MostrarOk($"Ticket #{ticket.Numero} puesto en espera ({ticket.Items.Count} ítem(s) · {ticket.TotalTexto}).");
    }

    [RelayCommand]
    private void AlternarPanelTicketsEnEspera()
    {
        if (TicketsEnEspera.Count == 0)
        {
            MostrarTicketsEnEspera = false;
            MostrarError("No hay tickets en espera.");
            return;
        }

        MostrarTicketsEnEspera = !MostrarTicketsEnEspera;
    }

    [RelayCommand]
    private void RetomarTicketEnEspera(TicketEnEsperaDto? ticket)
    {
        if (!ValidarPosEditable()) return;
        if (ticket is null) return;
        LimpiarMensaje();

        TicketsEnEspera.Remove(ticket);

        if (Carrito.Count > 0)
        {
            var actual = CrearSnapshotCarritoActual();
            TicketsEnEspera.Insert(0, actual);
        }

        Carrito.Clear();
        PagosCombinados.Clear();
        MontoPagoTexto = string.Empty;
        MontoRecibidoTexto = string.Empty;

        foreach (var item in ticket.Items)
        {
            Carrito.Add(new CartItemViewModel
            {
                ProductoId = item.ProductoId,
                Descripcion = item.Descripcion,
                PrecioUnitario = item.PrecioUnitario,
                CostoUnitario = item.CostoUnitario,
                IvaPorcentaje = item.IvaPorcentaje,
                Cantidad = item.Cantidad,
                DescuentoTexto = item.DescuentoTexto
            });
        }

        TipoDescuentoSeleccionado = ticket.TipoDescuento;
        DescuentoTexto = ticket.DescuentoTexto;
        ticket.RestaurarCliente();
        RecalcularTotal();

        MostrarTicketsEnEspera = false;
        NotificarTicketsEnEspera();
        GuardarEstadoPosLocal();
        MostrarOk($"Ticket #{ticket.Numero} retomado ({ticket.Items.Count} ítem(s)).");
    }

    [RelayCommand]
    private void DescartarTicketEnEspera(TicketEnEsperaDto? ticket)
    {
        if (ticket is null) return;
        TicketsEnEspera.Remove(ticket);
        if (TicketsEnEspera.Count == 0)
            MostrarTicketsEnEspera = false;

        NotificarTicketsEnEspera();
        GuardarEstadoPosLocal();
        MostrarOk($"Ticket #{ticket.Numero} descartado.");
    }

    [RelayCommand]
    private void VaciarCarrito()
    {
        if (!ValidarPosEditable()) return;
        if (Carrito.Count == 0) return;

        SolicitarAutorizacionSupervisor(
            $"Vaciar carrito completo ({Carrito.Count} ítem(s), total $ {TotalVenta:N2})",
            () =>
            {
                var cantItems = Carrito.Count;
                var totalVaciado = TotalVenta;
                Carrito.Clear();
                RecalcularTotal();
                GuardarEstadoPosLocal();
                _ = _api.RegistrarAuditoriaSilenciosaAsync(
                    "VACIAR_CARRITO",
                    "POS_CARRITO",
                    CajaActual?.Id.ToString(),
                    $"Vació carrito completo ({cantItems} ítem(s), total ${totalVaciado:N2})",
                    _terminal.Nombre);
                MostrarToast("Carrito vaciado", "Se limpió el ticket actual.", ToastTipo.Advertencia);
                return Task.CompletedTask;
            });
    }
}
