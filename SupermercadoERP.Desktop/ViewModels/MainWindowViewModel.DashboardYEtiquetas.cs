using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public record DashMedioPagoBarra(
    string MedioPago,
    decimal Total,
    int Cantidad,
    double Porcentaje,
    string PorcentajeTexto
);

public record DashAntifraudChip(
    string Etiqueta,
    long Cantidad,
    string AccionCodigo,
    bool EsCritico
)
{
    public string Texto => $"{Etiqueta}: {Cantidad}";
    public string FondoHex => Cantidad == 0 ? "#1E293B" : (EsCritico ? "#450A0A" : "#451A03");
    public string BordeHex => Cantidad == 0 ? "#334155" : (EsCritico ? "#DC2626" : "#D97706");
    public string TextoHex => Cantidad == 0 ? "#94A3B8" : (EsCritico ? "#FCA5A5" : "#FCD34D");
}

public partial class MainWindowViewModel
{
    public ObservableCollection<DashMedioPagoBarra> DashMediosPagoHoy { get; } = new();
    public ObservableCollection<DashAntifraudChip> DashChipsAntifraude { get; } = new();
    public bool HayDashMediosPagoHoy => DashMediosPagoHoy.Count > 0;
    public bool HayAlertasAntifraudeHoy => DashChipsAntifraude.Count > 0;
    [ObservableProperty] private bool _mostrarPanelDashboard;
    [ObservableProperty] private string _dashVentasHoyTexto = "$ 0,00";
    [ObservableProperty] private string _dashCantidadVentasTexto = "0 tickets hoy";
    [ObservableProperty] private string _dashTicketPromedioTexto = "$ 0,00";
    [ObservableProperty] private string _dashStockBajoTexto = "0";
    [ObservableProperty] private string _dashLotesAlertaTexto = "0";
    [ObservableProperty] private string _dashLotesDetalleTexto = "Sin alertas activas";
    [ObservableProperty] private string _dashActualizadoTexto = string.Empty;
    [ObservableProperty] private string _dashAlertasAntifraudeTexto = "0 eventos";
    [ObservableProperty] private string _dashAlertasDetalleTexto = "0 ítems quitados · 0 cajón · 0 PINs";
    [ObservableProperty] private string _dashSaludArcaTexto = "Verificando ARCA...";
    [ObservableProperty] private string _dashSaludBackupTexto = "Verificando backups...";
    [ObservableProperty] private string _dashSaludPendientesTexto = "Sin pendientes críticos";
    [ObservableProperty] private string _dashSaludProgresoTexto = "";

    // --- Panel Operativo de Turno (SUPERVISOR) ---
    [ObservableProperty] private string _supCajasAbiertasTexto = "0";
    [ObservableProperty] private string _supStockBajoTexto = "0";
    [ObservableProperty] private string _supLotesAlertaTexto = "0";
    [ObservableProperty] private string _supLotesDetalleTexto = "Sin alertas de vencimiento";
    [ObservableProperty] private string _supContracargosTexto = "0";
    [ObservableProperty] private string _supResumenActualizadoTexto = "Listo para supervisar el turno";

    [RelayCommand]
    private async Task CargarResumenSupervisorAsync()
    {
        if (!PuedeGestionOperativa) return;
        var res = await _api.ObtenerResumenOperativoAsync(_terminal.SucursalId);
        if (res is null)
        {
            SupResumenActualizadoTexto = "No se pudo actualizar el resumen operativo.";
            return;
        }

        SupCajasAbiertasTexto = res.CajasAbiertas.ToString();
        SupStockBajoTexto = res.StockBajo.ToString();
        SupLotesAlertaTexto = (res.LotesVencidos + res.LotesPorVencer).ToString();
        SupLotesDetalleTexto = res.LotesVencidos > 0
            ? $"{res.LotesVencidos} vencido(s), {res.LotesPorVencer} en próximos {res.DiasAlerta} días"
            : $"{res.LotesPorVencer} lote(s) en los próximos {res.DiasAlerta} días";
        SupContracargosTexto = res.ContracargosPendientes.ToString();
        SupResumenActualizadoTexto = $"Turno operativo · Actualizado a las {DateTime.Now:HH:mm:ss}";
        await CargarMonitorCajasAsync();
    }

    private (string Codigo, string Descripcion, decimal Precio)? _ultimoProductoRecibido;

    [RelayCommand]
    private async Task AbrirPanelDashboardAsync()
    {
        if (!EsAdmin) return;
        NotificarInteraccionGuia("ABRIR_DASHBOARD");
        MostrarPanelCaja = false;
        MostrarPanelUsuarios = false;
        MostrarPanelCategorias = false;
        MostrarPanelProductos = false;
        MostrarPanelStock = false;
        MostrarPanelVentas = false;
        MostrarPanelReportes = false;
        MostrarPanelCompras = false;
        MostrarPanelClientes = false;
        MostrarPanelFiscal = false;
        MostrarPanelAuditoria = false;
        MostrarPanelMantenimiento = false;
        AdminEnVistaPos = false;
        MostrarPanelDashboard = true;

        await CargarDashboardAsync();
    }

    [RelayCommand]
    private async Task AbrirLotesEnAlertaDesdeDashboardAsync()
    {
        if (!PuedeGestionOperativa) return;
        await AbrirPanelStockAsync();
        StockTabIndex = 1; // Vencimientos / Lotes (unificado en Stock e Inventario)
        await CargarLotesPorVencerAsync();
    }

    [RelayCommand]
    private async Task AbrirStockBajoDesdeDashboardAsync()
    {
        if (!PuedeGestionOperativa) return;
        await AbrirPanelStockAsync();
        StockTabIndex = 2; // Faltantes y Reposición (unificado en Stock e Inventario)
        await CargarStockBajoReposicionAsync();
    }

    [RelayCommand]
    private void CerrarPanelDashboard()
    {
        if (EsAdmin && AdminModoCajero)
        {
            EntrarAlPosComoAdmin();
            return;
        }
        MostrarPanelDashboard = false;
    }

    [RelayCommand]
    private async Task CargarDashboardAsync()
    {
        if (!EsAdmin) return;
        var res = await _api.ObtenerDashboardResumenAsync();
        if (res is null)
        {
            MostrarToast("Dashboard", "No se pudo actualizar el resumen del día.", ToastTipo.Advertencia);
            return;
        }

        DashVentasHoyTexto = $"$ {res.VentasHoy:N2}";
        DashCantidadVentasTexto = $"{res.CantidadVentasHoy} ticket(s) emitidos hoy";
        DashTicketPromedioTexto = $"$ {res.TicketPromedio:N2}";
        DashStockBajoTexto = res.StockBajo.ToString();
        DashLotesAlertaTexto = (res.LotesPorVencer + res.LotesVencidos).ToString();
        DashLotesDetalleTexto = res.LotesVencidos > 0
            ? $"{res.LotesVencidos} vencido(s), {res.LotesPorVencer} en próximos {res.DiasAlerta} días"
            : $"{res.LotesPorVencer} lote(s) en los próximos {res.DiasAlerta} días";
        DashActualizadoTexto = $"Actualizado a las {DateTime.Now:HH:mm:ss}";

        var aud = await _api.ObtenerResumenAuditoriaHoyAsync();
        DashChipsAntifraude.Clear();
        if (aud is not null)
        {
            var total = aud.TotalEventosAntifraude;
            DashAlertasAntifraudeTexto = $"{total} evento(s) hoy";
            DashAlertasDetalleTexto = total == 0
                ? "Sin operaciones sospechosas registradas hoy. Tocá cualquier categoría para auditar el historial."
                : "Tocá una alerta para ver quién la realizó, quién la autorizó, caja e IP.";

            void AgregarSiActivo(string etiqueta, long cant, string accion, bool critico)
            {
                if (cant > 0)
                    DashChipsAntifraude.Add(new(etiqueta, cant, accion, EsCritico: critico));
            }

            AgregarSiActivo("PIN fallido", aud.PinsFallidos, "PIN_SUPERVISOR_FALLIDO", true);
            AgregarSiActivo("Dif. arqueo", aud.DiferenciasArqueo, "DIFERENCIA_ARQUEO_CAJA", true);
            AgregarSiActivo("Anulaciones", aud.Anulaciones, "ANULAR_VENTA", true);
            AgregarSiActivo("Devoluciones", aud.Devoluciones, "DEVOLUCION_VENTA", false);
            AgregarSiActivo("Ítems quitados", aud.ItemsQuitados, "QUITAR_ITEM_CARRITO", false);
            AgregarSiActivo("Carritos vaciados", aud.CarritosVaciados, "VACIAR_CARRITO", false);
            AgregarSiActivo("Cajón manual", aud.AperturasCajon, "ABRIR_CAJON_MANUAL", false);
            AgregarSiActivo("Egresos caja", aud.EgresosCaja, "EGRESO_CAJA_MANUAL", false);
            AgregarSiActivo("PIN autorizado", aud.AutorizacionesPin, "AUTORIZACION_SUPERVISOR", false);
            AgregarSiActivo("Desc. >10%", aud.DescuentosAltos, "DESCUENTO_ALTO_VENTA", false);
            AgregarSiActivo("Bajas precio", aud.BajasPrecio, "BAJA_PRECIO_PRODUCTO", true);
            AgregarSiActivo("Stock - / Merma", aud.AjustesStockNegativo, "AJUSTE_STOCK_NEGATIVO", false);
            AgregarSiActivo("Crédito Cta.Cte.", aud.AjustesCreditoCliente, "AJUSTE_CREDITO_CLIENTE", true);
            AgregarSiActivo("Logins fallidos", aud.LoginsFallidos, "LOGIN_FALLIDO", true);
        }
        OnPropertyChanged(nameof(HayAlertasAntifraudeHoy));

        var diario = await _api.ObtenerResumenDiarioAsync(DateTime.Now.ToString("yyyy-MM-dd"));
        DashMediosPagoHoy.Clear();
        if (diario is not null && diario.PorMedioPago.Count > 0)
        {
            var sumaMedios = diario.PorMedioPago.Sum(x => x.Total);
            foreach (var mp in diario.PorMedioPago.OrderByDescending(x => x.Total))
            {
                var pct = sumaMedios > 0m ? (double)Math.Round((mp.Total / sumaMedios) * 100m, 1) : 0.0;
                DashMediosPagoHoy.Add(new DashMedioPagoBarra(
                    mp.MedioPago,
                    mp.Total,
                    mp.CantidadPagos,
                    pct,
                    $"{pct:0.#}%"));
            }
        }
        OnPropertyChanged(nameof(HayDashMediosPagoHoy));

        // Alertas tempranas de salud operativa (ARCA .pfx, backups, contingencia, contracargos)
        var chk = await _api.ObtenerChecklistProduccionAsync();
        if (chk is not null)
        {
            DashSaludProgresoTexto = $"{chk.Listos}/{chk.Total} controles OK ({chk.Porcentaje}%)";
            var arcaIt = chk.Items.FirstOrDefault(i => i.Codigo == "ARCA_FISCAL");
            var bkpIt = chk.Items.FirstOrDefault(i => i.Codigo == "BACKUPS_LOCALES");
            DashSaludArcaTexto = arcaIt is not null ? $"[{arcaIt.Estado}] {arcaIt.Detalle}" : "ARCA sin evaluar";
            DashSaludBackupTexto = bkpIt is not null ? $"[{bkpIt.Estado}] {bkpIt.Detalle}" : "Backups sin evaluar";
        }

        var cont = await _api.ObtenerContingenciaFiscalAsync(50);
        var contPend = cont.Count(c => string.Equals(c.Estado, "PENDIENTE", StringComparison.OrdinalIgnoreCase));
        var contras = await _api.ObtenerContracargosAsync("PENDIENTE");
        DashSaludPendientesTexto = (contPend == 0 && contras.Count == 0)
            ? "0 comprobantes en contingencia · 0 contracargos pendientes"
            : $"ATENCIÓN: {contPend} comprobante(s) en contingencia ARCA · {contras.Count} contracargo(s) electrónico(s) pendiente(s)";

        await CargarMonitorCajasAsync();
    }

    [RelayCommand]
    private async Task AbrirSemaforoProduccionDesdeDashboardAsync()
    {
        if (!EsAdmin) return;
        await AbrirPanelMantenimientoAsync();
        MantenimientoTabSeleccionado = 6; // Puesta en Producción
    }

    [RelayCommand]
    private void ImprimirEtiquetaRecepcion()
    {
        var cod = RecCodigoBarras.Trim();
        var desc = RecDescripcion.Trim();
        var costo = ParseDecimalFlexible(RecCostoUnitarioTexto);

        (string Codigo, string Descripcion, decimal Precio)? item = null;
        if (!string.IsNullOrEmpty(cod) && !string.IsNullOrEmpty(desc) && costo > 0m)
        {
            var iva = RecAplicarIva ? Math.Max(0m, ParseDecimalFlexible(RecIvaPorcentajeTexto)) : 0m;
            var impProv = Math.Max(0m, ParseDecimalFlexible(RecImpuestoProvincialTexto));
            var margen = Math.Max(0m, ParseDecimalFlexible(RecMargenPorcentajeTexto));
            var pv = Math.Round(costo * (1m + (iva / 100m) + (impProv / 100m)) * (1m + (margen / 100m)), 2, MidpointRounding.AwayFromZero);
            item = (cod, desc, pv);
        }
        else if (_ultimoProductoRecibido.HasValue)
        {
            item = _ultimoProductoRecibido.Value;
        }

        if (!item.HasValue)
        {
            MostrarToast("Sin datos para etiqueta", "Cargá o guardá un producto primero para imprimir su etiqueta.", ToastTipo.Advertencia);
            return;
        }

        GenerarYAbrirHojaEtiquetasA4(new[] { item.Value }, "Etiqueta — Recepción rápida");
    }

    [RelayCommand]
    private void ImprimirEtiquetasAjusteMasivo()
    {
        if (PreviewAjusteProductos.Count == 0)
        {
            MostrarToast("Sin vista previa", "Primero tocá 'Previsualizar' en Actualización masiva para generar las etiquetas.", ToastTipo.Advertencia);
            return;
        }

        var items = PreviewAjusteProductos
            .Select(p => (p.CodigoBarras, p.Descripcion, p.PrecioNuevo))
            .ToList();

        GenerarYAbrirHojaEtiquetasA4(items, $"Etiquetas — Actualización masiva ({items.Count})");
    }

    private void GenerarYAbrirHojaEtiquetasA4(IEnumerable<(string Codigo, string Descripcion, decimal Precio)> items, string titulo)
    {
        var lista = items.ToList();
        if (lista.Count == 0) return;

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='es'><head><meta charset='utf-8'/>");
        sb.AppendLine($"<title>{WebUtility.HtmlEncode(titulo)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page { size: A4; margin: 10mm; }");
        sb.AppendLine("body { font-family: system-ui, -apple-system, sans-serif; margin: 0; color: #111; }");
        sb.AppendLine(".grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; }");
        sb.AppendLine(".grid.cols-4 { grid-template-columns: repeat(4, 1fr); gap: 6px; }");
        sb.AppendLine(".card { border: 1.2px solid #111; border-radius: 5px; padding: 8px 10px; break-inside: avoid; page-break-inside: avoid; display: flex; flex-direction: column; justify-content: space-between; }");
        sb.AppendLine(".grid.cols-4 .card { padding: 6px 7px; }");
        sb.AppendLine(".desc { font-size: 12.5px; font-weight: 700; min-height: 28px; line-height: 1.2; margin-bottom: 4px; }");
        sb.AppendLine(".grid.cols-4 .desc { font-size: 10.5px; min-height: 24px; }");
        sb.AppendLine(".precio { font-size: 24px; font-weight: 900; font-family: monospace; letter-spacing: -0.5px; }");
        sb.AppendLine(".grid.cols-4 .precio { font-size: 18px; }");
        sb.AppendLine(".barcode { width: 100%; max-width: 48mm; height: auto; display: block; margin: 5px auto 0 auto; }");
        sb.AppendLine(".grid.cols-4 .barcode { max-width: 40mm; margin-top: 3px; }");
        sb.AppendLine(".cod { font-size: 11px; font-family: monospace; color: #444; margin-top: 4px; }");
        sb.AppendLine(".bar { margin-bottom: 12px; display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; }");
        sb.AppendLine(".controls { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; font-size: 13px; }");
        sb.AppendLine("@media print { .bar { display: none; } body { -webkit-print-color-adjust: exact; print-color-adjust: exact; } }");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<div class='bar'>");
        sb.AppendLine($"<strong>{WebUtility.HtmlEncode(titulo)} — <span id='total'>{lista.Count}</span> etiqueta(s)</strong>");
        sb.AppendLine("<div class='controls'>");
        sb.AppendLine("<label>Copias por producto: <input id='copias' type='number' min='1' max='500' value='1' style='width:68px;padding:4px;'/></label>");
        sb.AppendLine("<label>Diseño: <select id='cols' style='padding:4px;'><option value='3'>3 por fila (góndola)</option><option value='4'>4 por fila (paquetes)</option></select></label>");
        sb.AppendLine("<button onclick='window.print()' style='padding:8px 16px;font-weight:700;cursor:pointer;'>Imprimir A4</button>");
        sb.AppendLine("</div></div>");
        sb.AppendLine("<div class='grid' id='grid'>");
        foreach (var it in lista)
        {
            var codLimpio = it.Codigo.Trim();
            sb.AppendLine("<div class='card'>");
            sb.AppendLine($"<div class='desc'>{WebUtility.HtmlEncode(it.Descripcion)}</div>");
            sb.AppendLine($"<div class='precio'>$ {it.Precio:N2}</div>");
            if (EsEan13Valido(codLimpio))
                sb.AppendLine(GenerarSvgEan13(codLimpio));
            else
                sb.AppendLine($"<div class='cod'>COD: {WebUtility.HtmlEncode(codLimpio)}</div>");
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

        var ruta = Path.Combine(Path.GetTempPath(), $"etiquetas_erp_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        File.WriteAllText(ruta, sb.ToString(), Encoding.UTF8);

        try
        {
            Process.Start(new ProcessStartInfo(ruta) { UseShellExecute = true });
            MostrarToast("Etiquetas listas", $"Se generó la hoja A4 con {lista.Count} etiqueta(s).", ToastTipo.Exito);
        }
        catch (Exception ex)
        {
            MostrarToast("Etiquetas guardadas", $"Archivo en {ruta} ({ex.Message})", ToastTipo.Info);
        }
    }

    private static bool EsEan13Valido(string codigo)
    {
        if (codigo.Length != 13) return false;
        var suma = 0;
        for (var i = 0; i < 12; i++)
        {
            var c = codigo[i];
            if (c < '0' || c > '9') return false;
            suma += (c - '0') * (i % 2 == 0 ? 1 : 3);
        }
        var last = codigo[12];
        if (last < '0' || last > '9') return false;
        var digitoVerificador = (10 - (suma % 10)) % 10;
        return (last - '0') == digitoVerificador;
    }

    private static string GenerarSvgEan13(string codigo)
    {
        string[] codL = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
        string[] codG = ["0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111"];
        string[] codR = ["1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100"];
        string[] paridad = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

        var bits = new StringBuilder(95);
        var esGuard = new bool[95];

        void Agregar(string patron, bool guard)
        {
            var inicio = bits.Length;
            bits.Append(patron);
            if (guard)
            {
                for (var i = inicio; i < bits.Length; i++)
                    esGuard[i] = true;
            }
        }

        Agregar("101", true);
        var patronIzq = paridad[codigo[0] - '0'];
        for (var i = 0; i < 6; i++)
        {
            var d = codigo[i + 1] - '0';
            Agregar(patronIzq[i] == 'L' ? codL[d] : codG[d], false);
        }
        Agregar("01010", true);
        for (var i = 0; i < 6; i++)
        {
            var d = codigo[i + 7] - '0';
            Agregar(codR[d], false);
        }
        Agregar("101", true);

        const int quietIzq = 11;
        const int quietDer = 9;
        var anchoTotal = quietIzq + 95 + quietDer;

        var svg = new StringBuilder();
        svg.Append($"<svg class='barcode' viewBox='0 0 {anchoTotal} 62' xmlns='http://www.w3.org/2000/svg' shape-rendering='crispEdges' role='img' aria-label='EAN-13 {codigo}'>");
        svg.Append($"<rect x='0' y='0' width='{anchoTotal}' height='62' fill='#fff'/>");

        var col = 0;
        while (col < 95)
        {
            if (bits[col] != '1')
            {
                col++;
                continue;
            }

            var altura = esGuard[col] ? 50 : 44;
            var fin = col + 1;
            while (fin < 95 && bits[fin] == '1' && esGuard[fin] == esGuard[col])
                fin++;

            svg.Append($"<rect x='{quietIzq + col}' y='2' width='{fin - col}' height='{altura}' fill='#000'/>");
            col = fin;
        }

        svg.Append("<g font-family='monospace' font-size='9.5' font-weight='700' fill='#000'>");
        svg.Append($"<text x='8.5' y='57' text-anchor='end'>{codigo[0]}</text>");
        svg.Append($"<text x='{quietIzq + 3 + 21}' y='57' text-anchor='middle'>{codigo.Substring(1, 6)}</text>");
        svg.Append($"<text x='{quietIzq + 3 + 42 + 5 + 21}' y='57' text-anchor='middle'>{codigo.Substring(7, 6)}</text>");
        svg.Append("</g></svg>");

        return svg.ToString();
    }
}
