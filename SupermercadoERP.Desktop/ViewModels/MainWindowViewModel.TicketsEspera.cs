using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
    Action RestaurarCliente
)
{
    public string Titulo => $"#{Numero} · {CreadoEn:HH:mm} · {Items.Count} ítem(s)";
    public string TotalTexto => $"${TotalEstimado:N2}";
}

public partial class MainWindowViewModel
{
    private int _ultimoNumeroTicketEspera;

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
        Action restaurarCliente = () => ClientePosSeleccionado = clienteActual;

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
            RestaurarCliente: restaurarCliente
        );
    }

    [RelayCommand]
    private void SuspenderVenta()
    {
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
        MostrarOk($"Ticket #{ticket.Numero} descartado.");
    }

    [RelayCommand]
    private void VaciarCarrito()
    {
        if (Carrito.Count == 0) return;

        SolicitarAutorizacionSupervisor(
            $"Vaciar carrito completo ({Carrito.Count} ítem(s), total $ {TotalVenta:N2})",
            () =>
            {
                Carrito.Clear();
                RecalcularTotal();
                MostrarToast("Carrito vaciado", "Se limpió el ticket actual.", ToastTipo.Advertencia);
                return Task.CompletedTask;
            });
    }
}
