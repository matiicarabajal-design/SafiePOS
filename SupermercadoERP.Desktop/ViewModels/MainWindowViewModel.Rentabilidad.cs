using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<RentabilidadProductoDto> RentabilidadProductos { get; } = new();
    public ObservableCollection<RentabilidadCategoriaDto> RentabilidadCategorias { get; } = new();

    [ObservableProperty]
    private string _rentabilidadDesdeTexto = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).ToString("yyyy-MM-dd");

    [ObservableProperty]
    private string _rentabilidadHastaTexto = DateTime.Today.ToString("yyyy-MM-dd");

    [ObservableProperty]
    private string _rentabilidadTotalVentasTexto = "$ 0,00";

    [ObservableProperty]
    private string _rentabilidadTotalCostosTexto = "$ 0,00";

    [ObservableProperty]
    private string _rentabilidadGananciaTotalTexto = "$ 0,00";

    [ObservableProperty]
    private string _rentabilidadMargenGlobalTexto = "0%";

    [ObservableProperty]
    private string _mensajeRentabilidad = string.Empty;

    private bool TryLeerRangoRentabilidad(out DateOnly desde, out DateOnly hasta)
    {
        hasta = DateOnly.FromDateTime(DateTime.Today);
        if (!DateOnly.TryParseExact(RentabilidadDesdeTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out desde))
        {
            MensajeRentabilidad = "Fecha 'Desde' inválida (usá AAAA-MM-DD).";
            return false;
        }
        if (!DateOnly.TryParseExact(RentabilidadHastaTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out hasta))
        {
            MensajeRentabilidad = "Fecha 'Hasta' inválida (usá AAAA-MM-DD).";
            return false;
        }
        if (desde > hasta)
        {
            MensajeRentabilidad = "La fecha 'Desde' no puede ser mayor que 'Hasta'.";
            return false;
        }
        return true;
    }

    [RelayCommand]
    private async Task CargarRentabilidadAsync()
    {
        MensajeRentabilidad = string.Empty;
        if (!EsAdmin) return;
        if (!TryLeerRangoRentabilidad(out var desde, out var hasta)) return;

        var rep = await _api.ObtenerRentabilidadAsync(desde, hasta);
        if (rep is null)
        {
            MensajeRentabilidad = "No se pudo obtener el reporte de rentabilidad.";
            return;
        }

        RentabilidadTotalVentasTexto = $"$ {rep.TotalVentas:N2}";
        RentabilidadTotalCostosTexto = $"$ {rep.TotalCostos:N2}";
        RentabilidadGananciaTotalTexto = $"$ {rep.GananciaTotal:N2}";
        RentabilidadMargenGlobalTexto = $"{rep.MargenGlobalPorcentaje:0.##}%";

        RentabilidadProductos.Clear();
        foreach (var p in rep.PorProducto)
            RentabilidadProductos.Add(p);

        RentabilidadCategorias.Clear();
        foreach (var c in rep.PorCategoria)
            RentabilidadCategorias.Add(c);

        MensajeRentabilidad = $"Período {desde:dd/MM/yyyy} al {hasta:dd/MM/yyyy}: {rep.PorProducto.Count} producto(s) vendidos.";
    }

    [RelayCommand]
    private Task ExportarLibroIvaVentasCsvAsync() => ExportarLibroIvaAsync("ventas");

    [RelayCommand]
    private Task ExportarLibroIvaComprasCsvAsync() => ExportarLibroIvaAsync("compras");

    private async Task ExportarLibroIvaAsync(string tipo)
    {
        MensajeRentabilidad = string.Empty;
        if (!EsAdmin) return;
        if (!TryLeerRangoRentabilidad(out var desde, out var hasta)) return;

        var (ok, bytes, error) = await _api.DescargarLibroIvaCsvAsync(tipo, desde, hasta);
        if (!ok || bytes is null)
        {
            MensajeRentabilidad = $"Error al exportar Libro IVA {tipo}: {error}";
            return;
        }

        var carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "SupermercadoERP_Exportaciones");
        Directory.CreateDirectory(carpeta);

        var archivo = Path.Combine(carpeta, $"libro_iva_{tipo}_{desde:yyyyMMdd}_{hasta:yyyyMMdd}.csv");
        await File.WriteAllBytesAsync(archivo, bytes);
        MensajeRentabilidad = $"CSV exportado correctamente en: {archivo}";
    }
}
