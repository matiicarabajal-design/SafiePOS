using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public Action? OnRecepcionGuardada { get; set; }

    [ObservableProperty] private int _productosTabIndex;
    [ObservableProperty] private string _catalogoBusquedaTexto = string.Empty;
    [ObservableProperty] private string _catalogoResumenTexto = string.Empty;
    [ObservableProperty] private CategoriaDto? _catalogoCategoriaFiltro;
    [ObservableProperty] private int _catalogoPaginaActual = 1;
    [ObservableProperty] private int _catalogoTotalPaginas = 1;
    [ObservableProperty] private int _catalogoTotalRegistros;
    [ObservableProperty] private string _catalogoPaginacionTexto = "Página 1 de 1";
    public ObservableCollection<ProductoDto> ProductosCatalogoFiltrados { get; } = new();

    public bool CatalogoTienePaginaAnterior => CatalogoPaginaActual > 1;
    public bool CatalogoTienePaginaSiguiente => CatalogoPaginaActual < CatalogoTotalPaginas;

    [ObservableProperty] private string _recCodigoBarras = string.Empty;
    [ObservableProperty] private string _recDescripcion = string.Empty;
    [ObservableProperty] private string _recMarca = string.Empty;
    [ObservableProperty] private CategoriaDto? _recCategoriaSeleccionada;
    [ObservableProperty] private string _recUnidadMedida = "UN";
    [ObservableProperty] private string _recStockMinimoTexto = "0";
    [ObservableProperty] private string _recCantidadTexto = "1";
    [ObservableProperty] private string _recCostoUnitarioTexto = string.Empty;
    [ObservableProperty] private bool _recAplicarIva = true;
    [ObservableProperty] private string _recIvaPorcentajeTexto = "21";
    [ObservableProperty] private string _recImpuestoProvincialTexto = "0";
    [ObservableProperty] private string _recMargenPorcentajeTexto = "30";
    [ObservableProperty] private string _recPrecioVentaCalculadoTexto = "$ 0,00";
    [ObservableProperty] private string _recStockActualTexto = "Nuevo producto";
    [ObservableProperty] private string _mensajeRecepcionRapida = string.Empty;

    partial void OnCatalogoBusquedaTextoChanged(string value)
    {
        ActualizarCatalogoFiltrado();
        _ = BuscarCatalogoServidorAsync(resetPagina: true);
    }

    partial void OnCatalogoCategoriaFiltroChanged(CategoriaDto? value)
    {
        _ = BuscarCatalogoServidorAsync(resetPagina: true);
    }

    [RelayCommand]
    private async Task BuscarCatalogoServidorCommandEjecutarAsync() => await BuscarCatalogoServidorAsync(resetPagina: true);

    [RelayCommand]
    private async Task LimpiarFiltroCatalogoAsync()
    {
        CatalogoBusquedaTexto = string.Empty;
        CatalogoCategoriaFiltro = null;
        await BuscarCatalogoServidorAsync(resetPagina: true);
    }

    [RelayCommand]
    private async Task CatalogoPaginaAnteriorAsync()
    {
        if (CatalogoPaginaActual <= 1) return;
        CatalogoPaginaActual--;
        await BuscarCatalogoServidorAsync(resetPagina: false);
    }

    [RelayCommand]
    private async Task CatalogoPaginaSiguienteAsync()
    {
        if (CatalogoPaginaActual >= CatalogoTotalPaginas) return;
        CatalogoPaginaActual++;
        await BuscarCatalogoServidorAsync(resetPagina: false);
    }

    private async Task BuscarCatalogoServidorAsync(bool resetPagina)
    {
        if (resetPagina) CatalogoPaginaActual = 1;
        var res = await _api.BuscarProductosPaginadoAsync(
            q: CatalogoBusquedaTexto,
            categoriaId: CatalogoCategoriaFiltro?.Id,
            soloActivos: true,
            page: CatalogoPaginaActual,
            pageSize: 50);

        if (res is null)
        {
            ActualizarCatalogoFiltrado();
            return;
        }

        ProductosCatalogoFiltrados.Clear();
        foreach (var p in res.Items)
            ProductosCatalogoFiltrados.Add(p);

        CatalogoTotalRegistros = res.TotalRegistros;
        CatalogoTotalPaginas = Math.Max(1, res.TotalPaginas > 0 ? res.TotalPaginas : (int)Math.Ceiling(res.TotalRegistros / 50.0));
        CatalogoPaginaActual = Math.Clamp(res.Page, 1, CatalogoTotalPaginas);
        CatalogoResumenTexto = $"{CatalogoTotalRegistros:N0} producto(s)";
        CatalogoPaginacionTexto = $"Página {CatalogoPaginaActual} de {CatalogoTotalPaginas} · {CatalogoTotalRegistros:N0} producto(s)";
        OnPropertyChanged(nameof(CatalogoTienePaginaAnterior));
        OnPropertyChanged(nameof(CatalogoTienePaginaSiguiente));
    }
    partial void OnRecCostoUnitarioTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecAplicarIvaChanged(bool value) => RecalcularPrecioRecepcion();
    partial void OnRecIvaPorcentajeTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecImpuestoProvincialTextoChanged(string value) => RecalcularPrecioRecepcion();
    partial void OnRecMargenPorcentajeTextoChanged(string value) => RecalcularPrecioRecepcion();

    private void ActualizarCatalogoFiltrado()
    {
        var filtro = CatalogoBusquedaTexto?.Trim() ?? string.Empty;
        var items = string.IsNullOrEmpty(filtro)
            ? Productos.AsEnumerable()
            : Productos.Where(p =>
                p.Descripcion.Contains(filtro, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.CodigoBarras) && p.CodigoBarras.Contains(filtro, StringComparison.OrdinalIgnoreCase)));

        ProductosCatalogoFiltrados.Clear();
        foreach (var p in items)
            ProductosCatalogoFiltrados.Add(p);

        CatalogoResumenTexto = string.IsNullOrEmpty(filtro)
            ? $"{Productos.Count} producto(s)"
            : $"{ProductosCatalogoFiltrados.Count} de {Productos.Count} producto(s)";
    }

    [RelayCommand]
    private async Task AbrirRecepcionRapidaDesdeDashboardAsync()
    {
        if (!PuedeGestionOperativa) return;
        await AbrirPanelProductosAsync();
        ProductosTabIndex = 1;
    }

    [ObservableProperty] private string _recNumeroLote = string.Empty;
    [ObservableProperty] private string _recFechaVencimientoTexto = string.Empty;
    [ObservableProperty] private bool _estaBuscandoOpenFoodFacts;

    [RelayCommand]
    private async Task BuscarEnOpenFoodFactsAsync()
    {
        var cod = (RecCodigoBarras ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cod))
        {
            MensajeRecepcionRapida = "Ingresá o escaneá un código de barras antes de consultar Open Food Facts.";
            return;
        }

        EstaBuscandoOpenFoodFacts = true;
        MensajeRecepcionRapida = "Consultando Open Food Facts...";
        try
        {
            var info = await OpenFoodFactsService.BuscarPorCodigoAsync(cod);
            if (info is null)
            {
                MensajeRecepcionRapida = $"No se encontró '{cod}' en Open Food Facts (o sin conexión). Podés cargarlo manualmente.";
                return;
            }

            RecDescripcion = info.Descripcion;
            if (!string.IsNullOrWhiteSpace(info.Marca))
                RecMarca = info.Marca;

            MensajeRecepcionRapida = $"Autocompletado desde Open Food Facts: {info.Descripcion}";
            MostrarToast("Open Food Facts", $"Encontrado: {info.Descripcion}", ToastTipo.Exito);
        }
        finally
        {
            EstaBuscandoOpenFoodFacts = false;
        }
    }

    [RelayCommand]
    private void IrARecepcionNuevoProducto()
    {
        if (!PuedeGestionOperativa) return;
        RecCodigoBarras = string.Empty;
        RecDescripcion = string.Empty;
        RecMarca = string.Empty;
        RecCategoriaSeleccionada = Categorias.FirstOrDefault();
        RecUnidadMedida = "UN";
        RecStockMinimoTexto = "0";
        RecCantidadTexto = "1";
        RecCostoUnitarioTexto = string.Empty;
        RecNumeroLote = string.Empty;
        RecFechaVencimientoTexto = string.Empty;
        RecStockActualTexto = "Nuevo producto";
        MensajeRecepcionRapida = string.Empty;
        RecalcularPrecioRecepcion();
        ProductosTabIndex = 1;
    }

    private async Task CargarProductoEnRecepcionAsync(ProductoDto prod)
    {
        RecCodigoBarras = prod.CodigoBarras ?? string.Empty;
        RecDescripcion = prod.Descripcion;
        RecCategoriaSeleccionada = Categorias.FirstOrDefault(c => c.Id == prod.CategoriaId) ?? Categorias.FirstOrDefault();
        RecUnidadMedida = string.IsNullOrWhiteSpace(prod.UnidadMedida) ? "UN" : prod.UnidadMedida;
        RecStockMinimoTexto = prod.StockMinimo.ToString("0.##", CultureInfo.InvariantCulture);
        RecCantidadTexto = "0";
        ProductosTabIndex = 1;

        if (!string.IsNullOrWhiteSpace(RecCodigoBarras))
            await BuscarCodigoRecepcionAsync();
    }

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
            RecCategoriaSeleccionada ??= Categorias.FirstOrDefault();
            RecUnidadMedida = string.IsNullOrWhiteSpace(RecUnidadMedida) ? "UN" : RecUnidadMedida;
            RecStockActualTexto = "Nuevo producto (no existe en catálogo)";
            MensajeRecepcionRapida = "Código no registrado. Completá descripción, costo y margen para darlo de alta.";
            return;
        }

        RecDescripcion = prod.Descripcion;
        RecMarca = prod.Marca;
        RecCategoriaSeleccionada = Categorias.FirstOrDefault(c => c.Id == prod.CategoriaId) ?? Categorias.FirstOrDefault();
        RecUnidadMedida = string.IsNullOrWhiteSpace(prod.UnidadMedida) ? "UN" : prod.UnidadMedida;
        RecStockMinimoTexto = prod.StockMinimo.ToString("0.##", CultureInfo.InvariantCulture);
        RecCostoUnitarioTexto = prod.CostoUnitario > 0m
            ? prod.CostoUnitario.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;
        RecAplicarIva = prod.IvaPorcentaje > 0m;
        RecIvaPorcentajeTexto = (prod.IvaPorcentaje > 0m ? prod.IvaPorcentaje : 21m).ToString("0.##", CultureInfo.InvariantCulture);
        RecImpuestoProvincialTexto = prod.ImpuestoProvincialPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);
        if (prod.MargenPorcentaje > 0m)
            RecMargenPorcentajeTexto = prod.MargenPorcentaje.ToString("0.##", CultureInfo.InvariantCulture);

        RecStockActualTexto = $"Existente — Stock actual: {prod.StockActual:0.###} {RecUnidadMedida} · Venta actual: $ {prod.PrecioVenta:N2}";
        MensajeRecepcionRapida = prod.CostoUnitario > 0m
            ? $"Producto encontrado: {prod.Descripcion}. Ajustá datos o ingresá cantidad recibida (0 si solo editás) y confirmá."
            : $"Producto encontrado: {prod.Descripcion} (sin costo registrado; venta actual $ {prod.PrecioVenta:N2}). Ingresá el costo y margen para actualizar.";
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
        RecCategoriaSeleccionada ??= Categorias.FirstOrDefault();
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
        var unidad = string.IsNullOrWhiteSpace(RecUnidadMedida) ? "UN" : RecUnidadMedida.Trim().ToUpperInvariant();
        var stockMin = Math.Max(0m, ParseDecimalFlexible(RecStockMinimoTexto));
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

        var catId = RecCategoriaSeleccionada?.Id ?? Categorias.FirstOrDefault()?.Id;

        var req = new RecepcionRapidaRequest(
            CodigoBarras: cod,
            Descripcion: desc,
            Marca: string.IsNullOrWhiteSpace(RecMarca) ? null : RecMarca.Trim(),
            CantidadRecibida: Math.Max(0m, cant),
            CostoUnitario: costo,
            AplicarIva: RecAplicarIva,
            IvaPorcentaje: iva,
            ImpuestoProvincialPorcentaje: Math.Max(0m, impProv),
            MargenPorcentaje: Math.Max(0m, margen),
            CategoriaId: catId,
            UnidadMedida: unidad,
            StockMinimo: stockMin
        );

        var (ok, mensaje) = await _api.RegistrarRecepcionRapidaAsync(req);
        MensajeRecepcionRapida = ok ? mensaje : $"Error: {mensaje}";
        MostrarToast(ok ? "Recepción registrada" : "Error en recepción", mensaje, ok ? ToastTipo.Exito : ToastTipo.Error);
        if (ok)
        {
            var pvCalc = Math.Round(costo * (1m + (iva / 100m) + (Math.Max(0m, impProv) / 100m)) * (1m + (Math.Max(0m, margen) / 100m)), 2, MidpointRounding.AwayFromZero);
            _ultimoProductoRecibido = (cod, desc, pvCalc);
            OnRecepcionGuardada?.Invoke();
            await CargarProductosAsync();
            await ActualizarContadorStockBajoAsync();

            var vtoTxt = (RecFechaVencimientoTexto ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(vtoTxt))
            {
                var formatos = new[] { "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy" };
                if (DateOnly.TryParseExact(vtoTxt, formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fechaVto))
                {
                    var prodGuardado = Productos.FirstOrDefault(p => string.Equals(p.CodigoBarras, cod, StringComparison.OrdinalIgnoreCase));
                    if (prodGuardado is not null)
                    {
                        var numLote = string.IsNullOrWhiteSpace(RecNumeroLote)
                            ? $"LOTE-{DateTime.Now:yyyyMMdd}"
                            : RecNumeroLote.Trim();
                        var (okLote, errLote) = await _api.CrearLoteAsync(new CrearLoteRequest(
                            prodGuardado.Id,
                            numLote,
                            fechaVto,
                            Math.Max(0m, cant),
                            "Alta desde Recepción rápida"
                        ));
                        if (okLote)
                            MensajeRecepcionRapida += $" | Lote {numLote} (vto. {fechaVto:dd/MM/yyyy}) registrado.";
                        else
                            MensajeRecepcionRapida += $" | Aviso lote: {errLote}";
                    }
                }
                else
                {
                    MensajeRecepcionRapida += " | Formato de vencimiento inválido (usá dd/MM/aaaa).";
                }
            }
            RecCodigoBarras = string.Empty;
            RecDescripcion = string.Empty;
            RecMarca = string.Empty;
            RecUnidadMedida = "UN";
            RecStockMinimoTexto = "0";
            RecCantidadTexto = "1";
            RecCostoUnitarioTexto = string.Empty;
        RecNumeroLote = string.Empty;
        RecFechaVencimientoTexto = string.Empty;
            RecStockActualTexto = "Nuevo producto";
            RecalcularPrecioRecepcion();
        }
    }
}
