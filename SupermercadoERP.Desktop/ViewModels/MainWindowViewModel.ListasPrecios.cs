using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<ListaPrecioDto> ListasPrecios { get; } = new();

    [ObservableProperty]
    private ListaPrecioDto? _listaPrecioPosSeleccionada;

    [ObservableProperty]
    private string _listaNombreTexto = string.Empty;

    [ObservableProperty]
    private string _listaAjusteTexto = "0";

    [ObservableProperty]
    private bool _listaEsDefault;

    [ObservableProperty]
    private string _mensajeListasPrecios = string.Empty;

    partial void OnListaPrecioPosSeleccionadaChanged(ListaPrecioDto? value)
    {
        AplicarListaPrecioAlCarrito();
    }

    private decimal CalcularPrecioConLista(decimal precioBase)
    {
        var ajuste = ListaPrecioPosSeleccionada?.AjustePorcentaje ?? 0m;
        if (ajuste == 0m) return precioBase;
        var calculado = Math.Round(precioBase * (1m + (ajuste / 100m)), 2);
        return calculado < 0m ? 0m : calculado;
    }

    private void AplicarListaPrecioAlCarrito()
    {
        if (Carrito.Count == 0) return;

        foreach (var item in Carrito)
        {
            var prod = Productos.FirstOrDefault(p => p.Id == item.ProductoId);
            if (prod is null) continue;
            item.PrecioUnitario = CalcularPrecioConLista(prod.PrecioVenta);
        }

        RecalcularTotal();
    }

    [RelayCommand]
    private async Task CargarListasPreciosAsync()
    {
        var seleccionPreviaId = ListaPrecioPosSeleccionada?.Id;
        var listas = await _api.ObtenerListasPreciosAsync();

        ListasPrecios.Clear();
        if (listas.Count == 0)
        {
            ListasPrecios.Add(new ListaPrecioDto(0, "Minorista (Base)", 0m, true, true));
        }
        else
        {
            foreach (var l in listas)
                ListasPrecios.Add(l);
        }

        ListaPrecioPosSeleccionada =
            ListasPrecios.FirstOrDefault(l => l.Id == seleccionPreviaId)
            ?? ListasPrecios.FirstOrDefault(l => l.EsDefault)
            ?? ListasPrecios.FirstOrDefault();
    }

    [RelayCommand]
    private async Task CrearListaPrecioAsync()
    {
        MensajeListasPrecios = string.Empty;
        if (string.IsNullOrWhiteSpace(ListaNombreTexto))
        {
            MensajeListasPrecios = "Ingresá un nombre para la lista de precios.";
            return;
        }
        if (!TryParseDecimal(ListaAjusteTexto, out var ajuste) || ajuste < -90m || ajuste > 500m)
        {
            MensajeListasPrecios = "Ingresá un ajuste porcentual válido (ej. -10 para 10% menos, 15 para 15% más).";
            return;
        }

        var req = new CrearListaPrecioRequest(ListaNombreTexto.Trim(), ajuste, ListaEsDefault);
        var (ok, error) = await _api.CrearListaPrecioAsync(req);
        if (!ok)
        {
            MensajeListasPrecios = $"Error al crear lista: {error}";
            return;
        }

        ListaNombreTexto = string.Empty;
        ListaAjusteTexto = "0";
        ListaEsDefault = false;
        MensajeListasPrecios = "Lista de precios creada correctamente.";
        await CargarListasPreciosAsync();
    }

    [RelayCommand]
    private async Task DesactivarListaPrecioAsync(ListaPrecioDto? lista)
    {
        if (lista is null || lista.Id == 0) return;

        var (ok, error) = await _api.DesactivarListaPrecioAsync(lista.Id);
        if (!ok)
        {
            MensajeListasPrecios = $"No se pudo desactivar la lista: {error}";
            return;
        }

        MensajeListasPrecios = $"Lista '{lista.Nombre}' desactivada.";
        await CargarListasPreciosAsync();
    }
}
