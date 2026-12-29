using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public record VentaEnEsperaItem(
    Guid Id,
    string Etiqueta,
    string HoraTexto,
    int CantidadItems,
    decimal Total,
    List<CartItemViewModel> Items
);

public partial class MainWindowViewModel
{
    public ObservableCollection<VentaEnEsperaItem> VentasEnEspera { get; } = new();

    [ObservableProperty]
    private bool _hayVentasEnEspera;

    private int _contadorEspera = 1;

    [RelayCommand]
    private void PausarVentaActual()
    {
        if (Carrito.Count == 0)
        {
            if (VentasEnEspera.Count > 0)
            {
                RecuperarVentaEnEspera(VentasEnEspera[0]);
                return;
            }
            MostrarToast("Carrito vacío", "No hay productos para pausar ni ventas en espera.", ToastTipo.Info);
            return;
        }

        var copia = Carrito.Select(i => new CartItemViewModel
        {
            ProductoId = i.ProductoId,
            Descripcion = i.Descripcion,
            PrecioUnitario = i.PrecioUnitario,
            CostoUnitario = i.CostoUnitario,
            IvaPorcentaje = i.IvaPorcentaje,
            Cantidad = i.Cantidad
        }).ToList();

        var total = Carrito.Sum(i => i.Subtotal);
        var espera = new VentaEnEsperaItem(
            Id: Guid.NewGuid(),
            Etiqueta: $"Espera #{_contadorEspera++}",
            HoraTexto: DateTime.Now.ToString("HH:mm"),
            CantidadItems: copia.Count,
            Total: total,
            Items: copia
        );

        VentasEnEspera.Add(espera);
        HayVentasEnEspera = VentasEnEspera.Count > 0;

        Carrito.Clear();
        RecalcularTotal();
        MostrarToast("Venta en espera", $"{espera.Etiqueta} guardada ($ {total:N2}). Podés seguir cobrando.", ToastTipo.Info);
    }

    [RelayCommand]
    private void RecuperarVentaEnEspera(VentaEnEsperaItem? espera)
    {
        if (espera is null) return;

        // Si había otro carrito abierto, lo pausamos automáticamente para no perderlo
        if (Carrito.Count > 0)
            PausarVentaActual();

        Carrito.Clear();
        foreach (var item in espera.Items)
            Carrito.Add(item);

        VentasEnEspera.Remove(espera);
        HayVentasEnEspera = VentasEnEspera.Count > 0;
        RecalcularTotal();
        MostrarToast("Venta recuperada", $"Se retomó {espera.Etiqueta} ({espera.CantidadItems} ítems).", ToastTipo.Exito);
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
