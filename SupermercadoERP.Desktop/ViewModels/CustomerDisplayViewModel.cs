using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SupermercadoERP.Desktop.ViewModels;

public record CustomerDisplayItem(string Descripcion, decimal Cantidad, decimal PrecioUnitario, decimal Subtotal)
{
    public string CantidadYPrecio => $"{Cantidad:0.###} × ${PrecioUnitario:N2}";
}

public partial class CustomerDisplayViewModel : ViewModelBase
{
    [ObservableProperty] private string _nombreComercio = "SafiePOS";
    [ObservableProperty] private string _ultimoProductoNombre = "Bienvenido — Escaneando su compra...";
    [ObservableProperty] private string _ultimoProductoDetalle = string.Empty;
    [ObservableProperty] private decimal _subtotal;
    [ObservableProperty] private decimal _descuento;
    [ObservableProperty] private decimal _total;
    [ObservableProperty] private string _mensajePie = "Gracias por elegirnos";
    [ObservableProperty] private bool _hayItems;
    [ObservableProperty] private bool _tieneDescuento;

    public ObservableCollection<CustomerDisplayItem> Items { get; } = new();

    public void ActualizarDesdeCarrito(
        string nombreComercio,
        IReadOnlyList<CartItemViewModel> carrito,
        decimal subtotal,
        decimal descuento,
        decimal total)
    {
        NombreComercio = string.IsNullOrWhiteSpace(nombreComercio) ? "SafiePOS" : nombreComercio;
        Items.Clear();
        foreach (var item in carrito)
            Items.Add(new CustomerDisplayItem(item.Descripcion, item.Cantidad, item.PrecioUnitario, item.Subtotal));

        HayItems = Items.Count > 0;
        Subtotal = subtotal;
        Descuento = descuento;
        TieneDescuento = descuento > 0m;
        Total = total;

        if (Items.Count > 0)
        {
            var ult = Items[^1];
            UltimoProductoNombre = ult.Descripcion;
            UltimoProductoDetalle = $"{ult.CantidadYPrecio}  =  ${ult.Subtotal:N2}";
            MensajePie = $"{Items.Count} producto(s) en caja";
        }
        else
        {
            UltimoProductoNombre = "Caja lista para el próximo cliente";
            UltimoProductoDetalle = string.Empty;
            MensajePie = "Gracias por su compra";
        }
    }

    public void MostrarGraciasPorCompra(decimal totalCobrado, decimal vuelto)
    {
        Items.Clear();
        HayItems = false;
        Subtotal = totalCobrado;
        Descuento = 0m;
        TieneDescuento = false;
        Total = totalCobrado;
        UltimoProductoNombre = "¡Gracias por su compra!";
        UltimoProductoDetalle = vuelto > 0m ? $"Su vuelto: ${vuelto:N2}" : "Pago confirmado";
        MensajePie = "Que tenga un excelente día";
    }
}
