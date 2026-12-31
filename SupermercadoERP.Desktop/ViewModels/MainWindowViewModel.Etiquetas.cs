using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class EtiquetaItem : ObservableObject
{
    public ProductoDto Producto { get; }

    [ObservableProperty]
    private bool _seleccionado;

    public EtiquetaItem(ProductoDto producto, bool seleccionado = false)
    {
        Producto = producto;
        _seleccionado = seleccionado;
    }

    public string Codigo => string.IsNullOrWhiteSpace(Producto.CodigoBarras) ? $"ID {Producto.Id}" : Producto.CodigoBarras!;
    public string Descripcion => Producto.Descripcion;
    public string Unidad => string.IsNullOrWhiteSpace(Producto.UnidadMedida) ? "UN" : Producto.UnidadMedida!;
    public string PrecioTexto => $"$ {Producto.PrecioVenta:N2}";
}

public partial class MainWindowViewModel
{
    public ObservableCollection<EtiquetaItem> EtiquetasFiltradas { get; } = new();

    [ObservableProperty]
    private string _etiquetasBusquedaTexto = string.Empty;

    [ObservableProperty]
    private CategoriaDto? _etiquetasCategoriaFiltro;

    [ObservableProperty]
    private string _mensajeEtiquetas = string.Empty;

    partial void OnEtiquetasBusquedaTextoChanged(string value) => ActualizarListaEtiquetas();
    partial void OnEtiquetasCategoriaFiltroChanged(CategoriaDto? value) => ActualizarListaEtiquetas();

    [RelayCommand]
    private void ActualizarListaEtiquetas()
    {
        var seleccionadosPrevios = EtiquetasFiltradas
            .Where(e => e.Seleccionado)
            .Select(e => e.Producto.Id)
            .ToHashSet();

        var filtro = EtiquetasBusquedaTexto?.Trim() ?? string.Empty;
        var catId = EtiquetasCategoriaFiltro?.Id;

        var query = Productos.Where(p => p.Activo);

        if (catId.HasValue)
            query = query.Where(p => p.CategoriaId == catId.Value);

        if (!string.IsNullOrEmpty(filtro))
        {
            query = query.Where(p =>
                p.Descripcion.Contains(filtro, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.CodigoBarras) && p.CodigoBarras.Contains(filtro, StringComparison.OrdinalIgnoreCase)));
        }

        EtiquetasFiltradas.Clear();
        foreach (var prod in query.OrderBy(p => p.Descripcion))
            EtiquetasFiltradas.Add(new EtiquetaItem(prod, seleccionadosPrevios.Contains(prod.Id)));
    }

    [RelayCommand]
    private void LimpiarFiltroEtiquetas()
    {
        EtiquetasBusquedaTexto = string.Empty;
        EtiquetasCategoriaFiltro = null;
        MensajeEtiquetas = string.Empty;
        ActualizarListaEtiquetas();
    }

    [RelayCommand]
    private async Task CargarPreciosModificadosHoyAsync()
    {
        MensajeEtiquetas = "Consultando cambios de precio de hoy en el servidor...";
        var inicioHoy = new DateTimeOffset(DateTime.Today, DateTimeOffset.Now.Offset);
        var modificados = await _api.ObtenerProductosPreciosModificadosAsync(inicioHoy);

        EtiquetasFiltradas.Clear();
        foreach (var prod in modificados.OrderBy(p => p.Descripcion))
            EtiquetasFiltradas.Add(new EtiquetaItem(prod, seleccionado: true));

        if (modificados.Count == 0)
        {
            MensajeEtiquetas = "No se registraron cambios de precio hoy. Tocá 'Limpiar' para volver al catálogo completo.";
            MostrarToast("Etiquetas de góndola", "No hay cambios de precio registrados hoy.", ToastTipo.Info);
            return;
        }

        MensajeEtiquetas = $"{modificados.Count} producto(s) con cambio de precio hoy ya seleccionados. Tocá 'Generar hoja A4' para imprimir sus etiquetas.";
        MostrarToast("Etiquetas listas", $"{modificados.Count} precio(s) modificado(s) hoy cargados y seleccionados.", ToastTipo.Exito);
    }

    [RelayCommand]
    private void SeleccionarTodasEtiquetas()
    {
        foreach (var item in EtiquetasFiltradas)
            item.Seleccionado = true;
    }

    [RelayCommand]
    private void DeseleccionarTodasEtiquetas()
    {
        foreach (var item in EtiquetasFiltradas)
            item.Seleccionado = false;
    }

    [RelayCommand]
    private void GenerarHojaEtiquetasHtml()
    {
        MensajeEtiquetas = string.Empty;
        var elegidas = EtiquetasFiltradas.Where(e => e.Seleccionado).ToList();
        if (elegidas.Count == 0)
        {
            MensajeEtiquetas = "Seleccioná al menos un producto para generar las etiquetas.";
            return;
        }

        var culturaAr = CultureInfo.GetCultureInfo("es-AR");
        var fecha = DateTime.Now.ToString("dd/MM/yyyy", culturaAr);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='es'><head><meta charset='utf-8' />");
        sb.AppendLine("<title>Etiquetas de Góndola</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page { size: A4; margin: 8mm; }");
        sb.AppendLine("* { box-sizing: border-box; font-family: Arial, Helvetica, sans-serif; }");
        sb.AppendLine("body { margin: 0; padding: 0; background: #fff; color: #111; }");
        sb.AppendLine(".toolbar { padding: 10px 14px; background: #f3f4f6; border-bottom: 1px solid #d1d5db; display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; }");
        sb.AppendLine(".controls { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; font-size: 13px; }");
        sb.AppendLine(".toolbar button { padding: 8px 16px; font-size: 14px; font-weight: bold; cursor: pointer; background: #111827; color: #fff; border: none; border-radius: 6px; }");
        sb.AppendLine(".grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 5mm; padding: 8mm; }");
        sb.AppendLine(".grid.cols-4 { grid-template-columns: repeat(4, 1fr); gap: 3.5mm; }");
        sb.AppendLine(".tag { border: 1.5px dashed #374151; border-radius: 4px; padding: 7px 9px; min-height: 36mm; display: flex; flex-direction: column; justify-content: space-between; break-inside: avoid; page-break-inside: avoid; }");
        sb.AppendLine(".grid.cols-4 .tag { padding: 5px 6px; min-height: 32mm; }");
        sb.AppendLine(".desc { font-size: 11px; font-weight: 700; text-transform: uppercase; line-height: 1.2; max-height: 2.4em; overflow: hidden; margin-bottom: 3px; }");
        sb.AppendLine(".grid.cols-4 .desc { font-size: 9.5px; }");
        sb.AppendLine(".price-row { display: flex; align-items: baseline; justify-content: space-between; gap: 4px; }");
        sb.AppendLine(".price { font-size: 24px; font-weight: 900; letter-spacing: -0.5px; }");
        sb.AppendLine(".grid.cols-4 .price { font-size: 18px; }");
        sb.AppendLine(".unit { font-size: 10px; font-weight: 600; color: #4b5563; }");
        sb.AppendLine(".barcode { width: 100%; max-width: 48mm; height: auto; display: block; margin: 4px auto 2px auto; }");
        sb.AppendLine(".grid.cols-4 .barcode { max-width: 39mm; margin: 3px auto 1px auto; }");
        sb.AppendLine(".meta { display: flex; justify-content: space-between; gap: 4px; font-size: 9px; color: #4b5563; font-family: monospace; border-top: 1px solid #e5e7eb; padding-top: 3px; margin-top: 3px; }");
        sb.AppendLine("@media print { .toolbar { display: none; } .grid { padding: 0; } body { -webkit-print-color-adjust: exact; print-color-adjust: exact; } }");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<div class='toolbar'>");
        sb.AppendLine($"<span>Etiquetas de góndola generadas: <strong id='total'>{elegidas.Count}</strong></span>");
        sb.AppendLine("<div class='controls'>");
        sb.AppendLine("<label>Copias por producto: <input id='copias' type='number' min='1' max='500' value='1' style='width:68px;padding:4px;' /></label>");
        sb.AppendLine("<label>Diseño: <select id='cols' style='padding:4px;'><option value='3'>3 por fila (góndola)</option><option value='4'>4 por fila (paquetes)</option></select></label>");
        sb.AppendLine("<button onclick='window.print()'>Imprimir / Guardar PDF</button>");
        sb.AppendLine("</div></div>");
        sb.AppendLine("<div class='grid' id='grid'>");

        var fechaEnc = WebUtility.HtmlEncode(fecha);
        foreach (var item in elegidas)
        {
            var desc = WebUtility.HtmlEncode(item.Descripcion);
            var precio = WebUtility.HtmlEncode(item.Producto.PrecioVenta.ToString("N2", culturaAr));
            var unidad = WebUtility.HtmlEncode(item.Unidad);
            var codLimpio = item.Codigo.Trim();
            var codEnc = WebUtility.HtmlEncode(codLimpio);
            var esEan13 = EsEan13Valido(codLimpio);

            sb.AppendLine("<div class='tag'>");
            sb.AppendLine($"  <div class='desc'>{desc}</div>");
            sb.AppendLine("  <div class='price-row'>");
            sb.AppendLine($"    <span class='price'>$ {precio}</span>");
            sb.AppendLine($"    <span class='unit'>x {unidad}</span>");
            sb.AppendLine("  </div>");
            if (esEan13)
                sb.AppendLine("  " + GenerarSvgEan13(codLimpio));
            sb.AppendLine("  <div class='meta'>");
            sb.AppendLine($"    <span>{(esEan13 ? "EAN-13" : $"COD: {codEnc}")}</span>");
            sb.AppendLine($"    <span>{fechaEnc}</span>");
            sb.AppendLine("  </div>");
            sb.AppendLine("</div>");
        }

        sb.AppendLine("</div>");
        sb.AppendLine("<script>");
        sb.AppendLine("const grid = document.getElementById('grid');");
        sb.AppendLine("const baseCards = Array.from(grid.children).map(el => el.outerHTML);");
        sb.AppendLine("const copiasInput = document.getElementById('copias');");
        sb.AppendLine("const colsSelect = document.getElementById('cols');");
        sb.AppendLine("const totalSpan = document.getElementById('total');");
        sb.AppendLine("function renderizar(normalizar) {");
        sb.AppendLine("  const raw = parseInt(copiasInput.value, 10);");
        sb.AppendLine("  const n = Math.max(1, Math.min(500, Number.isFinite(raw) ? raw : 1));");
        sb.AppendLine("  if (normalizar) copiasInput.value = n;");
        sb.AppendLine("  const html = [];");
        sb.AppendLine("  for (const card of baseCards) { for (let i = 0; i < n; i++) html.push(card); }");
        sb.AppendLine("  grid.innerHTML = html.join('');");
        sb.AppendLine("  grid.classList.toggle('cols-4', colsSelect.value === '4');");
        sb.AppendLine("  totalSpan.textContent = baseCards.length * n;");
        sb.AppendLine("}");
        sb.AppendLine("copiasInput.addEventListener('input', () => renderizar(false));");
        sb.AppendLine("copiasInput.addEventListener('change', () => renderizar(true));");
        sb.AppendLine("colsSelect.addEventListener('change', () => renderizar(true));");
        sb.AppendLine("</script></body></html>");

        var carpeta = Path.Combine(Path.GetTempPath(), "SupermercadoERP_Etiquetas");
        Directory.CreateDirectory(carpeta);
        var archivo = Path.Combine(carpeta, $"etiquetas_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        File.WriteAllText(archivo, sb.ToString(), Encoding.UTF8);

        try
        {
            Process.Start(new ProcessStartInfo(archivo) { UseShellExecute = true });
            MensajeEtiquetas = $"Hoja generada con {elegidas.Count} etiqueta(s): {archivo}";
        }
        catch (Exception ex)
        {
            MensajeEtiquetas = $"Archivo guardado en {archivo} (no se pudo abrir automáticamente: {ex.Message})";
        }
    }
}
