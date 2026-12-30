using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace SupermercadoERP.Desktop.Services;

public static class TicketService
{
    public static bool EsComprobanteSimulado(ComprobanteFiscalDto? comprobante) =>
        comprobante is not null &&
        (string.Equals(comprobante.Modo, "SIMULADO", StringComparison.OrdinalIgnoreCase)
         || (!string.IsNullOrWhiteSpace(comprobante.Cae) &&
             comprobante.Cae.StartsWith("SIMULADO", StringComparison.OrdinalIgnoreCase)));

    public static string ConstruirTextoTermico(
        VentaDetalleDto venta,
        int ancho = 42,
        string nombreComercio = "SUPERMERCADO ERP",
        ConfiguracionFiscalDto? fiscal = null,
        ComprobanteFiscalDto? comprobante = null)
    {
        var cultura = new CultureInfo("es-AR");
        var sep = new string('-', ancho);
        var sb = new StringBuilder();

        string Centrar(string s)
        {
            s = s.Trim();
            if (s.Length >= ancho) return s[..ancho];
            var pad = (ancho - s.Length) / 2;
            return new string(' ', pad) + s;
        }

        string LineaDosCol(string izq, string der)
        {
            var disp = ancho - der.Length - 1;
            if (disp < 1) return (izq + " " + der)[..Math.Min(ancho, izq.Length + der.Length + 1)];
            if (izq.Length > disp) izq = izq[..disp];
            return izq + new string(' ', ancho - izq.Length - der.Length) + der;
        }

        var titulo = !string.IsNullOrWhiteSpace(fiscal?.RazonSocial) ? fiscal.RazonSocial : nombreComercio;
        sb.AppendLine(Centrar(titulo));
        if (fiscal is not null)
        {
            if (!string.IsNullOrWhiteSpace(fiscal.Cuit))
                sb.AppendLine(Centrar($"CUIT: {fiscal.Cuit}"));
            if (!string.IsNullOrWhiteSpace(fiscal.CondicionIva))
                sb.AppendLine(Centrar(fiscal.CondicionIva));
            if (!string.IsNullOrWhiteSpace(fiscal.DomicilioComercial))
                sb.AppendLine(Centrar(fiscal.DomicilioComercial));
            if (!string.IsNullOrWhiteSpace(fiscal.IngresosBrutos))
                sb.AppendLine(Centrar($"IIBB: {fiscal.IngresosBrutos}"));
            if (!string.IsNullOrWhiteSpace(fiscal.InicioActividades))
                sb.AppendLine(Centrar($"Inicio Act.: {fiscal.InicioActividades}"));
        }

        var esSimulado = EsComprobanteSimulado(comprobante);
        if (esSimulado)
        {
            sb.AppendLine(new string('*', ancho));
            sb.AppendLine(Centrar("DOCUMENTO NO VALIDO COMO FACTURA"));
            sb.AppendLine(Centrar("MODO SIMULADO - SIN VALIDEZ FISCAL"));
            sb.AppendLine(new string('*', ancho));
        }

        if (comprobante is not null)
        {
            var esNc = comprobante.TipoComprobanteAfip is 3 or 8 or 13;
            sb.AppendLine(sep);
            if (esSimulado)
            {
                var tipoSim = esNc ? "NC SIMULADA (X)" : "COMPROBANTE SIMULADO (X)";
                sb.AppendLine(Centrar($"{tipoSim} {comprobante.PuntoVenta:D4}-{comprobante.NumeroComprobante:D8}"));
                sb.AppendLine(Centrar($"SIN VALIDEZ FISCAL | Venta #{venta.Id}"));
            }
            else
            {
                var tipoTxt = esNc ? "NOTA DE CREDITO" : "FACTURA";
                sb.AppendLine(Centrar($"{tipoTxt} {comprobante.NumeroFormateado}"));
                sb.AppendLine(Centrar($"Cod. {comprobante.TipoComprobanteAfip:D3} | Venta #{venta.Id}"));
            }
        }
        else
        {
            sb.AppendLine(Centrar($"Comprobante interno #{venta.Id}"));
        }
        sb.AppendLine(Centrar($"{venta.CreadoEn.ToLocalTime():dd/MM/yyyy HH:mm:ss}"));
        sb.AppendLine(Centrar($"Caja #{venta.CajaId} | Usuario #{venta.UsuarioId}"));

        if (string.Equals(venta.Estado, "ANULADA", StringComparison.OrdinalIgnoreCase))
            sb.AppendLine(Centrar("*** VENTA ANULADA ***"));

        sb.AppendLine(sep);
        foreach (var item in venta.Items)
        {
            var desc = item.Descripcion.Length > ancho ? item.Descripcion[..ancho] : item.Descripcion;
            sb.AppendLine(desc);
            var det = $"  {item.Cantidad:0.###} x {item.PrecioUnitario.ToString("C2", cultura)}";
            var sub = item.Subtotal.ToString("C2", cultura);
            sb.AppendLine(LineaDosCol(det, sub));
        }

        sb.AppendLine(sep);
        sb.AppendLine(LineaDosCol("Subtotal", venta.Subtotal.ToString("C2", cultura)));
        if (venta.Descuento > 0)
            sb.AppendLine(LineaDosCol("Descuento", "-" + venta.Descuento.ToString("C2", cultura)));
        sb.AppendLine(LineaDosCol("TOTAL", venta.Total.ToString("C2", cultura)));
        sb.AppendLine(sep);

        sb.AppendLine("Pagos:");
        foreach (var pago in venta.Pagos)
            sb.AppendLine(LineaDosCol("  " + pago.MedioPagoNombre, pago.Monto.ToString("C2", cultura)));

        if (comprobante is not null && esSimulado)
        {
            sb.AppendLine(sep);
            sb.AppendLine(Centrar("*** MODO SIMULADO (PRUEBA) ***"));
            sb.AppendLine(Centrar("SIN CAE - NO VALIDO COMO FACTURA"));
        }
        else if (comprobante is not null && !string.IsNullOrWhiteSpace(comprobante.Cae))
        {
            sb.AppendLine(sep);
            sb.AppendLine(Centrar("Comprobante Autorizado ARCA"));
            sb.AppendLine(LineaDosCol("CAE:", comprobante.Cae));
            if (!string.IsNullOrWhiteSpace(comprobante.CaeVencimiento))
                sb.AppendLine(LineaDosCol("Vto. CAE:", comprobante.CaeVencimiento));
        }

        sb.AppendLine(sep);
        sb.AppendLine(Centrar("Gracias por su compra"));
        return sb.ToString();
    }

    public static string GenerarYAbrirTicket(VentaDetalleDto venta, string nombreComercio = "SUPERMERCADO ERP")
    {
        var carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SafiePOS",
            "tickets");
        Directory.CreateDirectory(carpeta);

        var archivo = Path.Combine(carpeta, $"ticket_{venta.Id}.html");
        var html = ConstruirHtml(venta, nombreComercio);
        File.WriteAllText(archivo, html, Encoding.UTF8);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Process.Start(new ProcessStartInfo { FileName = archivo, UseShellExecute = true });
        }
        else
        {
            Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = archivo, UseShellExecute = false });
        }

        return archivo;
    }

    private static string ConstruirHtml(VentaDetalleDto venta, string nombreComercio)
    {
        var cultura = new CultureInfo("es-AR");
        var sb = new StringBuilder();

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"es\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\" />");
        sb.AppendLine($"<title>Ticket #{venta.Id}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page { size: 80mm auto; margin: 4mm; }");
        sb.AppendLine("body { font-family: 'Courier New', monospace; width: 72mm; margin: 0 auto; font-size: 12px; color: #000; }");
        sb.AppendLine(".center { text-align: center; }");
        sb.AppendLine(".right { text-align: right; }");
        sb.AppendLine(".bold { font-weight: bold; }");
        sb.AppendLine(".line { border-top: 1px dashed #000; margin: 6px 0; }");
        sb.AppendLine("table { width: 100%; border-collapse: collapse; }");
        sb.AppendLine("td { padding: 2px 0; vertical-align: top; }");
        sb.AppendLine(".anulada { border: 1px solid #000; padding: 3px; margin: 6px 0; text-align: center; font-weight: bold; }");
        sb.AppendLine("@media print { .no-print { display: none; } }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");

        sb.AppendLine($"<div class=\"center bold\">{WebUtility.HtmlEncode(nombreComercio)}</div>");
        sb.AppendLine($"<div class=\"center\">Comprobante interno #{venta.Id}</div>");
        sb.AppendLine($"<div class=\"center\">{venta.CreadoEn.ToLocalTime():dd/MM/yyyy HH:mm:ss}</div>");
        sb.AppendLine($"<div class=\"center\">Caja #{venta.CajaId} | Usuario #{venta.UsuarioId}</div>");

        if (string.Equals(venta.Estado, "ANULADA", StringComparison.OrdinalIgnoreCase))
            sb.AppendLine("<div class=\"anulada\">*** VENTA ANULADA ***</div>");

        sb.AppendLine("<div class=\"line\"></div>");
        sb.AppendLine("<table>");
        foreach (var item in venta.Items)
        {
            var desc = WebUtility.HtmlEncode(item.Descripcion);
            sb.AppendLine("<tr>");
            sb.AppendLine($"<td colspan=\"2\">{desc}</td>");
            sb.AppendLine("</tr>");
            sb.AppendLine("<tr>");
            sb.AppendLine($"<td>{item.Cantidad:0.###} x {item.PrecioUnitario.ToString("C2", cultura)}</td>");
            sb.AppendLine($"<td class=\"right\">{item.Subtotal.ToString("C2", cultura)}</td>");
            sb.AppendLine("</tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<div class=\"line\"></div>");
        sb.AppendLine("<table>");
        sb.AppendLine($"<tr><td>Subtotal</td><td class=\"right\">{venta.Subtotal.ToString("C2", cultura)}</td></tr>");
        if (venta.Descuento > 0)
            sb.AppendLine($"<tr><td>Descuento</td><td class=\"right\">-{venta.Descuento.ToString("C2", cultura)}</td></tr>");
        sb.AppendLine($"<tr class=\"bold\"><td>TOTAL</td><td class=\"right\">{venta.Total.ToString("C2", cultura)}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<div class=\"line\"></div>");
        sb.AppendLine("<div class=\"bold\">Pagos:</div>");
        sb.AppendLine("<table>");
        foreach (var pago in venta.Pagos)
        {
            var medio = WebUtility.HtmlEncode(pago.MedioPagoNombre);
            sb.AppendLine($"<tr><td>{medio}</td><td class=\"right\">{pago.Monto.ToString("C2", cultura)}</td></tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<div class=\"line\"></div>");
        sb.AppendLine("<div class=\"center\">Gracias por su compra</div>");
        sb.AppendLine("<div class=\"center no-print\" style=\"margin-top:12px;\">");
        sb.AppendLine("<button onclick=\"window.print()\">Imprimir</button>");
        sb.AppendLine("</div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    public static string GenerarYAbrirFacturaA4(
        VentaDetalleDto venta,
        ConfiguracionFiscalDto? fiscal = null,
        ComprobanteFiscalDto? comprobante = null,
        string nombreComercio = "SUPERMERCADO ERP")
    {
        var carpeta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SafiePOS",
            "facturas_a4");
        Directory.CreateDirectory(carpeta);

        var prefijo = comprobante is not null ? $"comp_{comprobante.Letra}_{comprobante.NumeroComprobante}" : $"venta_{venta.Id}";
        var archivo = Path.Combine(carpeta, $"{prefijo}.html");
        var html = ConstruirHtmlFacturaA4(venta, fiscal, comprobante, nombreComercio);
        File.WriteAllText(archivo, html, Encoding.UTF8);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Process.Start(new ProcessStartInfo { FileName = archivo, UseShellExecute = true });
        }
        else
        {
            Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = archivo, UseShellExecute = false });
        }

        return archivo;
    }

    public static string ConstruirHtmlFacturaA4(
        VentaDetalleDto venta,
        ConfiguracionFiscalDto? fiscal,
        ComprobanteFiscalDto? comprobante,
        string nombreComercio = "SUPERMERCADO ERP")
    {
        var cultura = new CultureInfo("es-AR");
        var razon = WebUtility.HtmlEncode(!string.IsNullOrWhiteSpace(fiscal?.RazonSocial) ? fiscal.RazonSocial : nombreComercio);
        var cuit = WebUtility.HtmlEncode(fiscal?.Cuit ?? "-");
        var condIva = WebUtility.HtmlEncode(fiscal?.CondicionIva ?? "CONSUMIDOR FINAL");
        var domicilio = WebUtility.HtmlEncode(fiscal?.DomicilioComercial ?? "-");
        var iibb = WebUtility.HtmlEncode(fiscal?.IngresosBrutos ?? "-");
        var inicioAct = WebUtility.HtmlEncode(fiscal?.InicioActividades ?? "-");

        var esSimulado = EsComprobanteSimulado(comprobante);
        var letra = esSimulado ? "X" : (comprobante?.Letra ?? "X");
        var codAfip = esSimulado
            ? "NO FISCAL"
            : (comprobante is not null ? $"COD. {comprobante.TipoComprobanteAfip:D3}" : "NO FISCAL");
        var esNc = comprobante?.TipoComprobanteAfip is 3 or 8 or 13;
        var tituloComp = esSimulado
            ? "COMPROBANTE SIMULADO (NO VÁLIDO COMO FACTURA)"
            : (comprobante is null
                ? "COMPROBANTE DE VENTA"
                : (esNc ? "NOTA DE CRÉDITO" : "FACTURA"));
        var numeroComp = comprobante is not null
            ? $"{comprobante.PuntoVenta:D4}-{comprobante.NumeroComprobante:D8}"
            : $"0000-{venta.Id:D8}";
        var fechaStr = comprobante?.FechaEmision ?? venta.CreadoEn.ToLocalTime().ToString("dd/MM/yyyy");
        var clienteNombre = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(venta.ClienteNombre) ? "Consumidor Final" : venta.ClienteNombre);

        // Si es Factura/NC A, desglosar neto e IVA 21% estimado en el resumen
        var esLetraA = string.Equals(letra, "A", StringComparison.OrdinalIgnoreCase);
        var netoA = esLetraA ? Math.Round(venta.Total / 1.21m, 2, MidpointRounding.AwayFromZero) : venta.Subtotal;
        var ivaA = esLetraA ? Math.Round(venta.Total - netoA, 2, MidpointRounding.AwayFromZero) : 0m;

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"es\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\" />");
        sb.AppendLine($"<title>{tituloComp} {letra} {numeroComp}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page { size: A4; margin: 12mm; }");
        sb.AppendLine("body { font-family: 'Segoe UI', Arial, sans-serif; color: #111; margin: 0; padding: 16px; background: #fff; font-size: 13px; }");
        sb.AppendLine(".sheet { max-width: 820px; margin: 0 auto; border: 1.5px solid #1e293b; padding: 20px; }");
        sb.AppendLine(".header { display: grid; grid-template-columns: 1fr 90px 1fr; border-bottom: 1.5px solid #1e293b; padding-bottom: 14px; gap: 12px; }");
        sb.AppendLine(".letra-box { border: 2px solid #1e293b; text-align: center; padding: 6px; align-self: start; }");
        sb.AppendLine(".letra { font-size: 36px; font-weight: 800; line-height: 1; }");
        sb.AppendLine(".cod { font-size: 10px; font-weight: 700; margin-top: 4px; }");
        sb.AppendLine(".emisor h1 { margin: 0 0 6px 0; font-size: 20px; }");
        sb.AppendLine(".meta { text-align: right; }");
        sb.AppendLine(".meta h2 { margin: 0 0 6px 0; font-size: 18px; }");
        sb.AppendLine(".receptor { padding: 10px 0; border-bottom: 1px solid #cbd5e1; display: flex; justify-content: space-between; }");
        sb.AppendLine("table { width: 100%; border-collapse: collapse; margin-top: 14px; }");
        sb.AppendLine("th { background: #f1f5f9; border-bottom: 1.5px solid #1e293b; padding: 8px; text-align: left; font-size: 12px; }");
        sb.AppendLine("td { border-bottom: 1px solid #e2e8f0; padding: 7px 8px; }");
        sb.AppendLine(".right { text-align: right; }");
        sb.AppendLine(".totales { margin-top: 16px; margin-left: auto; width: 320px; border-top: 1.5px solid #1e293b; padding-top: 8px; }");
        sb.AppendLine(".tot-row { display: flex; justify-content: space-between; padding: 3px 0; }");
        sb.AppendLine(".tot-final { font-size: 17px; font-weight: 800; border-top: 1px solid #94a3b8; margin-top: 4px; padding-top: 6px; }");
        sb.AppendLine(".fiscal-footer { margin-top: 22px; border-top: 1.5px solid #1e293b; padding-top: 12px; display: flex; justify-content: space-between; align-items: center; }");
        sb.AppendLine(".cae-box { font-family: monospace; font-size: 13px; }");
        sb.AppendLine(".btn-print { margin-top: 16px; text-align: center; }");
        sb.AppendLine(".btn-print button { padding: 10px 24px; font-size: 14px; font-weight: 600; background: #059669; color: #fff; border: none; border-radius: 6px; cursor: pointer; }");
        sb.AppendLine(".simulado-banner { background: #dc2626; color: #fff; text-align: center; font-weight: 800; font-size: 15px; padding: 10px; letter-spacing: 0.5px; margin-bottom: 14px; border-radius: 4px; }");
        sb.AppendLine(".simulado-watermark { position: relative; }");
        sb.AppendLine("@media print { .no-print { display: none; } body { padding: 0; } .sheet { border: none; } }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<div class=\"sheet\">");
        if (esSimulado)
            sb.AppendLine("<div class=\"simulado-banner\">DOCUMENTO NO VÁLIDO COMO FACTURA — MODO SIMULADO (SIN VALIDEZ FISCAL ANTE ARCA)</div>");

        sb.AppendLine("<div class=\"header\">");
        sb.AppendLine($"<div class=\"emisor\"><h1>{razon}</h1><div>Domicilio: {domicilio}</div><div>Condición IVA: <strong>{condIva}</strong></div></div>");
        sb.AppendLine($"<div class=\"letra-box\"><div class=\"letra\">{WebUtility.HtmlEncode(letra)}</div><div class=\"cod\">{WebUtility.HtmlEncode(codAfip)}</div></div>");
        sb.AppendLine($"<div class=\"meta\"><h2>{tituloComp}</h2><div><strong>N° {WebUtility.HtmlEncode(numeroComp)}</strong></div><div>Fecha: {WebUtility.HtmlEncode(fechaStr)}</div><div>CUIT: {cuit}</div><div>IIBB: {iibb} · Inicio Act.: {inicioAct}</div></div>");
        sb.AppendLine("</div>");

        sb.AppendLine($"<div class=\"receptor\"><div><strong>Cliente:</strong> {clienteNombre}</div><div><strong>Venta:</strong> #{venta.Id} · <strong>Caja:</strong> #{venta.CajaId}</div></div>");

        sb.AppendLine("<table><thead><tr><th>Descripción</th><th class=\"right\">Cant.</th><th class=\"right\">Precio Unit.</th><th class=\"right\">Desc.</th><th class=\"right\">Subtotal</th></tr></thead><tbody>");
        foreach (var item in venta.Items)
        {
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(item.Descripcion)}</td><td class=\"right\">{item.Cantidad:0.###}</td><td class=\"right\">{item.PrecioUnitario.ToString("C2", cultura)}</td><td class=\"right\">{item.Descuento.ToString("C2", cultura)}</td><td class=\"right\"><strong>{item.Subtotal.ToString("C2", cultura)}</strong></td></tr>");
        }
        sb.AppendLine("</tbody></table>");

        sb.AppendLine("<div class=\"totales\">");
        if (esLetraA)
        {
            sb.AppendLine($"<div class=\"tot-row\"><span>Importe Neto Gravado</span><span>{netoA.ToString("C2", cultura)}</span></div>");
            sb.AppendLine($"<div class=\"tot-row\"><span>IVA 21%</span><span>{ivaA.ToString("C2", cultura)}</span></div>");
        }
        else
        {
            sb.AppendLine($"<div class=\"tot-row\"><span>Subtotal</span><span>{venta.Subtotal.ToString("C2", cultura)}</span></div>");
        }
        if (venta.Descuento > 0m)
            sb.AppendLine($"<div class=\"tot-row\"><span>Descuento</span><span>-{venta.Descuento.ToString("C2", cultura)}</span></div>");
        sb.AppendLine($"<div class=\"tot-row tot-final\"><span>TOTAL</span><span>{venta.Total.ToString("C2", cultura)}</span></div>");
        sb.AppendLine("</div>");

        if (comprobante is not null && esSimulado)
        {
            sb.AppendLine("<div class=\"fiscal-footer\" style=\"border-top-color:#dc2626; color:#991b1b;\">");
            sb.AppendLine("<div><strong>MODO SIMULADO — DOCUMENTO NO VÁLIDO COMO FACTURA</strong><br/>Este comprobante fue generado únicamente para pruebas y NO posee CAE ni validez fiscal ante ARCA / AFIP.</div>");
            sb.AppendLine("</div>");
        }
        else if (comprobante is not null && !string.IsNullOrWhiteSpace(comprobante.Cae))
        {
            var qrSafe = WebUtility.HtmlEncode(comprobante.QrUrl ?? string.Empty);
            sb.AppendLine("<div class=\"fiscal-footer\">");
            sb.AppendLine($"<div style=\"font-size:11px; color:#475569;\"><strong>Comprobante Autorizado ARCA / AFIP</strong><br/>Modo: {WebUtility.HtmlEncode(comprobante.Modo)}<br/>Verificación QR: <a href=\"{qrSafe}\">{qrSafe}</a></div>");
            sb.AppendLine($"<div class=\"cae-box\"><div><strong>CAE N°:</strong> {WebUtility.HtmlEncode(comprobante.Cae)}</div><div><strong>Vto. CAE:</strong> {WebUtility.HtmlEncode(comprobante.CaeVencimiento ?? "-")}</div></div>");
            sb.AppendLine("</div>");
        }

        sb.AppendLine("</div>");
        sb.AppendLine("<div class=\"btn-print no-print\"><button onclick=\"window.print()\">Imprimir / Guardar como PDF A4</button></div>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }
}
