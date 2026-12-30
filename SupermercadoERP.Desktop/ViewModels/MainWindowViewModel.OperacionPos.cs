using System;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    // === 1. CONSULTA RÁPIDA DE PRECIO (F3) ===
    [ObservableProperty] private bool _mostrarModalConsultaPrecio;
    [ObservableProperty] private string _textoConsultaPrecio = "";
    [ObservableProperty] private string _consultaPrecioNombre = "Escaneá o buscá un producto...";
    [ObservableProperty] private string _consultaPrecioCodigo = "";
    [ObservableProperty] private string _consultaPrecioValor = "$0,00";
    [ObservableProperty] private string _consultaPrecioDetalle = "Presioná Enter para buscar o Esc para cerrar";
    [ObservableProperty] private bool _consultaPrecioEncontrado;

    [RelayCommand]
    private void AbrirConsultaPrecio()
    {
        TextoConsultaPrecio = "";
        ConsultaPrecioEncontrado = false;
        ConsultaPrecioNombre = "Escaneá o buscá un producto...";
        ConsultaPrecioCodigo = "";
        ConsultaPrecioValor = "$0,00";
        ConsultaPrecioDetalle = "Presioná Enter para consultar sin modificar el carrito";
        MostrarModalConsultaPrecio = true;
    }

    [RelayCommand]
    private void CerrarConsultaPrecio() => MostrarModalConsultaPrecio = false;

    [RelayCommand]
    private void BuscarConsultaPrecio()
    {
        var q = (TextoConsultaPrecio ?? "").Trim();
        if (string.IsNullOrEmpty(q)) return;

        var escaneo = BalanzaParser.Parsear(q);
        var cod = escaneo.CodigoBusqueda;

        var prod = Productos.FirstOrDefault(p =>
                       string.Equals(p.CodigoBarras, cod, StringComparison.OrdinalIgnoreCase) ||
                       (escaneo.CodigoAlternativo is not null && string.Equals(p.CodigoBarras, escaneo.CodigoAlternativo, StringComparison.OrdinalIgnoreCase)))
                   ?? Productos.FirstOrDefault(p =>
                       p.Descripcion.Contains(q, StringComparison.OrdinalIgnoreCase));

        if (prod is null)
        {
            ConsultaPrecioEncontrado = false;
            ConsultaPrecioNombre = $"No se encontró: {q}";
            ConsultaPrecioCodigo = "";
            ConsultaPrecioValor = "---";
            ConsultaPrecioDetalle = "Verificá el código de barras o el nombre del producto";
            return;
        }

        ConsultaPrecioEncontrado = true;
        ConsultaPrecioNombre = prod.Descripcion;
        ConsultaPrecioCodigo = string.IsNullOrWhiteSpace(prod.CodigoBarras) ? $"ID #{prod.Id}" : $"EAN: {prod.CodigoBarras}";
        ConsultaPrecioValor = $"${prod.PrecioVenta:N2}";
        ConsultaPrecioDetalle = escaneo.EsEtiquetaBalanza
            ? "Producto pesable (etiqueta de balanza)"
            : "Precio unitario de lista";
        TextoConsultaPrecio = "";
    }

    // === 2. CONTADOR DE BILLETES PARA CIERRE DE CAJA ===
    [ObservableProperty] private string _billetes20000 = "";
    [ObservableProperty] private string _billetes10000 = "";
    [ObservableProperty] private string _billetes2000 = "";
    [ObservableProperty] private string _billetes1000 = "";
    [ObservableProperty] private string _billetes500 = "";
    [ObservableProperty] private string _billetes200 = "";
    [ObservableProperty] private string _billetes100 = "";
    [ObservableProperty] private string _monedasOtros = "";

    partial void OnBilletes20000Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes10000Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes2000Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes1000Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes500Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes200Changed(string value) => RecalcularContadorBilletes();
    partial void OnBilletes100Changed(string value) => RecalcularContadorBilletes();
    partial void OnMonedasOtrosChanged(string value) => RecalcularContadorBilletes();

    private static int ParseCant(string? s)
        => int.TryParse((s ?? "").Trim(), out var n) && n > 0 ? n : 0;

    private static decimal ParseMonedas(string? s)
        => decimal.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 0m;

    private void RecalcularContadorBilletes()
    {
        var total = PosCalculationService.CalcularTotalBilletes(
            ParseCant(Billetes20000),
            ParseCant(Billetes10000),
            ParseCant(Billetes2000),
            ParseCant(Billetes1000),
            ParseCant(Billetes500),
            ParseCant(Billetes200),
            ParseCant(Billetes100),
            ParseMonedas(MonedasOtros));

        MontoCierreCajaTexto = total > 0m ? total.ToString("0.##", CultureInfo.InvariantCulture) : "";
    }

    [RelayCommand]
    private void LimpiarContadorBilletes()
    {
        Billetes20000 = "";
        Billetes10000 = "";
        Billetes2000 = "";
        Billetes1000 = "";
        Billetes500 = "";
        Billetes200 = "";
        Billetes100 = "";
        MonedasOtros = "";
        MontoCierreCajaTexto = "";
    }
}
