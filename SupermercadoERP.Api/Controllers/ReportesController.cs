using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Reportes;

namespace SupermercadoERP.Api.Controllers;

[Authorize(Roles = "ADMIN")]
[ApiController]
[Route("api/v1/[controller]")]
public class ReportesController : ControllerBase
{
    private readonly IReporteRepository _repository;

    public ReportesController(IReporteRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("ventas-diarias")]
    public async Task<IActionResult> ObtenerVentasDiarias([FromQuery] string? fecha = null)
    {
        DateOnly fechaConsulta;
        if (string.IsNullOrWhiteSpace(fecha))
        {
            fechaConsulta = DateOnly.FromDateTime(DateTime.Now);
        }
        else if (!DateOnly.TryParse(fecha, out fechaConsulta))
        {
            return BadRequest(new { mensaje = "Formato de fecha inválido. Usá YYYY-MM-DD." });
        }

        var resumen = await _repository.ObtenerResumenDiarioAsync(fechaConsulta);
        return Ok(resumen);
    }

    [HttpGet("stock-bajo")]
    public async Task<IActionResult> ObtenerStockBajo(
        [FromQuery] long sucursalId = 1,
        [FromQuery] bool incluirSinMinimo = false)
    {
        var lista = await _repository.ObtenerStockBajoAsync(sucursalId, incluirSinMinimo);
        return Ok(lista);
    }

    [HttpGet("rentabilidad")]
    public async Task<IActionResult> ObtenerRentabilidad(
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null)
    {
        if (!TryParseRangoFechas(desde, hasta, out var fechaDesde, out var fechaHasta, out var error))
            return BadRequest(new { mensaje = error });

        var resumen = await _repository.ObtenerRentabilidadAsync(fechaDesde, fechaHasta);
        return Ok(resumen);
    }

    [HttpGet("libro-iva-ventas")]
    public async Task<IActionResult> ExportarLibroIvaVentas(
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null)
    {
        if (!TryParseRangoFechas(desde, hasta, out var fechaDesde, out var fechaHasta, out var error))
            return BadRequest(new { mensaje = error });

        var items = await _repository.ObtenerLibroIvaVentasAsync(fechaDesde, fechaHasta);
        var sb = new StringBuilder();
        sb.AppendLine("Fecha;Tipo;VentaId;Cliente;NetoGravado;IVA;Total");

        var inv = CultureInfo.InvariantCulture;
        foreach (var item in items)
        {
            sb.AppendLine($"{item.CreadoEn:yyyy-MM-dd HH:mm};{item.TipoComprobante};{item.VentaId};{EscaparCsv(item.Cliente)};{item.NetoGravado.ToString("0.00", inv)};{item.IvaTotal.ToString("0.00", inv)};{item.Total.ToString("0.00", inv)}");
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"libro_iva_ventas_{fechaDesde:yyyyMMdd}_{fechaHasta:yyyyMMdd}.csv");
    }

    [HttpGet("libro-iva-compras")]
    public async Task<IActionResult> ExportarLibroIvaCompras(
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null)
    {
        if (!TryParseRangoFechas(desde, hasta, out var fechaDesde, out var fechaHasta, out var error))
            return BadRequest(new { mensaje = error });

        var items = await _repository.ObtenerLibroIvaComprasAsync(fechaDesde, fechaHasta);
        var sb = new StringBuilder();
        sb.AppendLine("Fecha;CompraId;Proveedor;Comprobante;NetoEstimado21;IVAEstimado21;Total");

        var inv = CultureInfo.InvariantCulture;
        foreach (var item in items)
        {
            var neto = Math.Round(item.Total / 1.21m, 2);
            var iva = item.Total - neto;
            sb.AppendLine($"{item.CreadoEn:yyyy-MM-dd HH:mm};{item.CompraId};{EscaparCsv(item.Proveedor)};{EscaparCsv(item.Comprobante)};{neto.ToString("0.00", inv)};{iva.ToString("0.00", inv)};{item.Total.ToString("0.00", inv)}");
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"libro_iva_compras_{fechaDesde:yyyyMMdd}_{fechaHasta:yyyyMMdd}.csv");
    }

    private static bool TryParseRangoFechas(
        string? desde, string? hasta,
        out DateOnly fechaDesde, out DateOnly fechaHasta, out string error)
    {
        error = string.Empty;
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        fechaDesde = new DateOnly(hoy.Year, hoy.Month, 1);
        fechaHasta = hoy;

        if (!string.IsNullOrWhiteSpace(desde) && !DateOnly.TryParse(desde, out fechaDesde))
        {
            error = "Fecha 'desde' inválida. Usá YYYY-MM-DD.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(hasta) && !DateOnly.TryParse(hasta, out fechaHasta))
        {
            error = "Fecha 'hasta' inválida. Usá YYYY-MM-DD.";
            return false;
        }
        if (fechaDesde > fechaHasta)
        {
            error = "La fecha 'desde' no puede ser mayor que 'hasta'.";
            return false;
        }
        return true;
    }

    private static string EscaparCsv(string valor)
    {
        if (valor.Contains(';') || valor.Contains('"') || valor.Contains('\n'))
            return $"\"{valor.Replace("\"", "\"\"")}\"";
        return valor;
    }
}
