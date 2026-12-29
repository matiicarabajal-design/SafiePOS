using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public Action? OnRecepcionGuardada { get; set; }

    [ObservableProperty] private string _recCodigoBarras = string.Empty;
    [ObservableProperty] private string _recDescripcion = string.Empty;
    [ObservableProperty] private string _recMarca = string.Empty;
    [ObservableProperty] private string _recCantidadTexto = "1";
    [ObservableProperty] private string _recCostoUnitarioTexto = string.Empty;
    [ObservableProperty] private bool _recAplicarIva = true;
    [ObservableProperty] private string _recIvaPorcentajeTexto = "21";
    [ObservableProperty] private string _recImpuestoProvincialTexto = "0";
    [ObservableProperty] private string _recMargenPorcentajeTexto = "30";
    [ObservableProperty] private string _recPrecioVentaCalculadoTexto = "$ 0,00";
    [ObservableProperty] private string _recStockActualTexto = "Nuevo producto";
    [ObservableProperty] private string _mensajeRecepcionRapida = string.Empty;

    partial void OnRecCostoUnitarioTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecAplicarIvaChanged(bool value) => RecalcularPrecioRecepcion();
    partial void OnRecIvaPorcentajeTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecImpuestoProvincialTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecMargenPorcentajeTextoChanged(string value) => RecalcularPrecioRecepcion();

    private static decimal ParseDecimalFlexible(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return 0m;
        var norm = texto.Trim().Replace(',', '.');
        return decimal.TryParse(norm, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : 0m;
    }

    private void RecalcularPrecioRecepcion()
    {
        var costo = ParseDecimalFlexible(RecCostoUnitarioTexto);
        if (costo <= 0m)
        {
            RecPrecioVentaCalculadoTexto = "$ 0,00";
            return;
        }

        var iva = RecAplicarIva ? Math.Max(0m, ParseDecimalFlexible(RecIvaPorcentajeTexto)) : 0m;
        var impProv = Math.Max(0m, ParseDecimalFlexible(RecImpuestoProvincialTexto));
        var margen = Math.Max(0m, ParseDecimalFlexible(RecMargenPorcentajeTexto));

        var costoConImp = costo * (1m + (iva / 100m) + (impProv / 100m));
        var pv = Math.Round(costoConImp * (1m + (margen / 100m)), 2, MidpointRounding.AwayFromZero);
        RecPrecioVentaCalculadoTexto = $"$ {pv:N2}";
    }

    [RelayCommand]
    private async Task BuscarCodigoRecepcionAsync()
    {
        MensajeRecepcionRapida = string.Empty;
        var cod = RecCodigoBarras.Trim();
        if (string.IsNullOrEmpty(cod))
        {
            MensajeRecepcionRapida = "Escaneá o ingresá un código de barras para buscar.";
            return;
        }

        var prod = await _api.BuscarProductoRecepcionAsync(cod);
        if (prod is null)
        {
            RecStockActualTexto = "Nuevo producto (no existe en catálogo)";
            MensajeRecepcionRapida = "Código no registrado. Completá descripción, costo y margen para darlo de alta.";
            return;
        }

        RecDescripcion = prod.Descripcion;
        RecMarca = prod.Marca;
        RecCostoUnitarioTexto = prod.CostoUnitario.ToString("0.##", CultureInfo.InvariantCulture);
        RecAplicarIva = prod.IvaPorcentaje > 0m;
        RecIvaPorcentajeTexto = (prod.IvaPorcentaje > 0m ? prod.IvaPorcentaje : 21m).ToString("0.##", CultureInfo.InvariantCulture);
        RecImpuestoProvincialTexto = prod.ImpuestoProvincialPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);
        if (prod.MargenPorcentaje > 0m)
            RecMargenPorcentajeTexto = prod.MargenPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);

        RecStockActualTexto = $"Existente — Stock actual: {prod.StockActual:0.###} u.";
        MensajeRecepcionRapida = $"Producto encontrado: {prod.Descripcion}. Ingresá cantidad recibida y confirmá.";
        RecalcularPrecioRecepcion();
    }

    [RelayCommand]
    private async Task GenerarCodigoInternoRecepcionAsync()
    {
        MensajeRecepcionRapida = string.Empty;
        var codigo = await _api.GenerarCodigoInternoAsync();
        if (string.IsNullOrEmpty(codigo))
        {
            MensajeRecepcionRapida = "No se pudo generar un código interno.";
            return;
        }

        RecCodigoBarras = codigo;
        RecStockActualTexto = "Nuevo producto (código interno EAN-13)";
        MensajeRecepcionRapida = $"Código interno generado: {codigo}. Completá los datos y guardá.";
    }

    [RelayCommand]
    private async Task GuardarRecepcionRapidaAsync()
    {
        MensajeRecepcionRapida = string.Empty;
        if (!PuedeGestionOperativa) return;

        var cod = RecCodigoBarras.Trim();
        var desc = RecDescripcion.Trim();
        var cant = ParseDecimalFlexible(RecCantidadTexto);
        var costo = ParseDecimalFlexible(RecCostoUnitarioTexto);
        var iva = RecAplicarIva ? ParseDecimalFlexible(RecIvaPorcentajeTexto) : 0m;
        var impProv = ParseDecimalFlexible(RecImpuestoProvincialTexto);
        var margen = ParseDecimalFlexible(RecMargenPorcentajeTexto);

        if (string.IsNullOrEmpty(cod) || string.IsNullOrEmpty(desc) || costo <= 0m)
        {
            MensajeRecepcionRapida = "Completá código de barras, descripción y un costo unitario mayor a 0.";
            return;
        }

        var req = new RecepcionRapidaRequest(
            CodigoBarras: cod,
            Descripcion: desc,
            Marca: string.IsNullOrWhiteSpace(RecMarca) ? null : RecMarca.Trim(),
            CantidadRecibida: Math.Max(0m, cant),
            CostoUnitario: costo,
            AplicarIva: RecAplicarIva,
            IvaPorcentaje: iva,
            ImpuestoProvincialPorcentaje: Math.Max(0m, impProv),
            MargenPorcentaje: Math.Max(0m, margen)
        );

        var (ok, mensaje) = await _api.RegistrarRecepcionRapidaAsync(req);
        MensajeRecepcionRapida = ok ? mensaje : $"Error: {mensaje}";
        MostrarToast(ok ? "Recepción registrada" : "Error en recepción", mensaje, ok ? ToastTipo.Exito : ToastTipo.Error);
        if (ok)
        {
            var pvCalc = Math.Round(costo * (1m + (iva / 100m) + (Math.Max(0m, impProv) / 100m)) * (1m + (Math.Max(0m, margen) / 100m)), 2, MidpointRounding.AwayFromZero);
            _ultimoProductoRecibido = (cod, desc, pvCalc);
            OnRecepcionGuardada?.Invoke();
            RecCodigoBarras = string.Empty;
            RecDescripcion = string.Empty;
            RecMarca = string.Empty;
            RecCantidadTexto = "1";
            RecCostoUnitarioTexto = string.Empty;
            RecStockActualTexto = "Nuevo producto";
            RecalcularPrecioRecepcion();
        }
    }
}
