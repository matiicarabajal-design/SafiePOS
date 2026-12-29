using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SupermercadoERP.Application.Reportes;

namespace SupermercadoERP.Api.Controllers;

[Authorize(Roles = "ADMIN")]
[ApiController]
[Route("api/v1/[controller]")]
public class ReportesController : ControllerBase
{
    private readonly IReporteRepository _repository;
    private readonly IConfiguration _config;

    public ReportesController(IReporteRepository repository, IConfiguration config)
    {
        _repository = repository;
        _config = config;
    }

    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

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
            return BadRequest("Formato de fecha inválido. Usá YYYY-MM-DD.");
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
            return BadRequest(new { error });

        var desdeDt = fechaDesde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = fechaHasta.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();

        var productos = new List<object>();
        decimal totalVentas = 0m;
        decimal totalCostos = 0m;

        const string sqlProd = """
            SELECT p.id,
                   p.descripcion,
                   COALESCE(c.nombre, 'Sin categoría') AS categoria,
                   SUM(vd.cantidad) AS cantidad_vendida,
                   SUM(vd.subtotal) AS venta_total,
                   SUM(vd.cantidad * vd.costo_unitario) AS costo_total
            FROM venta_detalles vd
            INNER JOIN ventas v ON v.id = vd.venta_id
            INNER JOIN productos p ON p.id = vd.producto_id
            LEFT JOIN categorias c ON c.id = p.categoria_id
            WHERE v.anulada_por IS NULL
              AND v.creado_en >= @desde
              AND v.creado_en < @hasta
            GROUP BY p.id, p.descripcion, c.nombre
            ORDER BY (SUM(vd.subtotal) - SUM(vd.cantidad * vd.costo_unitario)) DESC;
            """;

        await using (var cmd = new NpgsqlCommand(sqlProd, conn))
        {
            cmd.Parameters.AddWithValue("desde", desdeDt);
            cmd.Parameters.AddWithValue("hasta", hastaExcl);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var venta = r.GetDecimal(4);
                var costo = r.GetDecimal(5);
                var ganancia = venta - costo;
                var margen = venta > 0m ? Math.Round((ganancia / venta) * 100m, 2) : 0m;

                totalVentas += venta;
                totalCostos += costo;

                productos.Add(new
                {
                    productoId = r.GetInt64(0),
                    descripcion = r.GetString(1),
                    categoria = r.GetString(2),
                    cantidadVendida = r.GetDecimal(3),
                    ventaTotal = venta,
                    costoTotal = costo,
                    ganancia = ganancia,
                    margenPorcentaje = margen
                });
            }
        }

        var categorias = new List<object>();
        const string sqlCat = """
            SELECT COALESCE(c.nombre, 'Sin categoría') AS categoria,
                   SUM(vd.subtotal) AS venta_total,
                   SUM(vd.cantidad * vd.costo_unitario) AS costo_total
            FROM venta_detalles vd
            INNER JOIN ventas v ON v.id = vd.venta_id
            INNER JOIN productos p ON p.id = vd.producto_id
            LEFT JOIN categorias c ON c.id = p.categoria_id
            WHERE v.anulada_por IS NULL
              AND v.creado_en >= @desde
              AND v.creado_en < @hasta
            GROUP BY COALESCE(c.nombre, 'Sin categoría')
            ORDER BY (SUM(vd.subtotal) - SUM(vd.cantidad * vd.costo_unitario)) DESC;
            """;

        await using (var cmd = new NpgsqlCommand(sqlCat, conn))
        {
            cmd.Parameters.AddWithValue("desde", desdeDt);
            cmd.Parameters.AddWithValue("hasta", hastaExcl);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var venta = r.GetDecimal(1);
                var costo = r.GetDecimal(2);
                var ganancia = venta - costo;
                var margen = venta > 0m ? Math.Round((ganancia / venta) * 100m, 2) : 0m;

                categorias.Add(new
                {
                    categoria = r.GetString(0),
                    ventaTotal = venta,
                    costoTotal = costo,
                    ganancia = ganancia,
                    margenPorcentaje = margen
                });
            }
        }

        var gananciaTotal = totalVentas - totalCostos;
        var margenGlobal = totalVentas > 0m ? Math.Round((gananciaTotal / totalVentas) * 100m, 2) : 0m;

        return Ok(new
        {
            desde = fechaDesde,
            hasta = fechaHasta,
            totalVentas,
            totalCostos,
            gananciaTotal,
            margenGlobalPorcentaje = margenGlobal,
            porProducto = productos,
            porCategoria = categorias
        });
    }

    [HttpGet("libro-iva-ventas")]
    public async Task<IActionResult> ExportarLibroIvaVentas(
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null)
    {
        if (!TryParseRangoFechas(desde, hasta, out var fechaDesde, out var fechaHasta, out var error))
            return BadRequest(new { error });

        var desdeDt = fechaDesde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = fechaHasta.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();

        const string sql = """
            SELECT v.creado_en,
                   v.id,
                   COALESCE(c.nombre, 'Consumidor Final') AS cliente,
                   ROUND(SUM(vd.subtotal / (1 + (COALESCE(vd.iva_porcentaje, 21) / 100.0))), 2) AS neto_gravado,
                   ROUND(SUM(vd.subtotal - (vd.subtotal / (1 + (COALESCE(vd.iva_porcentaje, 21) / 100.0)))), 2) AS iva_total,
                   v.total
            FROM ventas v
            INNER JOIN venta_detalles vd ON vd.venta_id = v.id
            LEFT JOIN clientes c ON c.id = v.cliente_id
            WHERE v.anulada_por IS NULL
              AND v.creado_en >= @desde
              AND v.creado_en < @hasta
            GROUP BY v.id, v.creado_en, c.nombre, v.total
            ORDER BY v.creado_en ASC, v.id ASC;
            """;

        var sb = new StringBuilder();
        sb.AppendLine("Fecha;VentaId;Cliente;NetoGravado;IVA;Total");

        var inv = CultureInfo.InvariantCulture;
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue("desde", desdeDt);
            cmd.Parameters.AddWithValue("hasta", hastaExcl);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var fecha = r.GetDateTime(0).ToString("yyyy-MM-dd HH:mm");
                var id = r.GetInt64(1);
                var cliente = EscaparCsv(r.GetString(2));
                var neto = r.GetDecimal(3).ToString("0.00", inv);
                var iva = r.GetDecimal(4).ToString("0.00", inv);
                var total = r.GetDecimal(5).ToString("0.00", inv);
                sb.AppendLine($"{fecha};{id};{cliente};{neto};{iva};{total}");
            }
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
            return BadRequest(new { error });

        var desdeDt = fechaDesde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = fechaHasta.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();

        const string sql = """
            SELECT c.creado_en,
                   c.id,
                   p.razon_social,
                   COALESCE(c.numero_comprobante, '') AS comprobante,
                   c.total
            FROM compras c
            INNER JOIN proveedores p ON p.id = c.proveedor_id
            WHERE c.creado_en >= @desde
              AND c.creado_en < @hasta
            ORDER BY c.creado_en ASC, c.id ASC;
            """;

        var sb = new StringBuilder();
        sb.AppendLine("Fecha;CompraId;Proveedor;Comprobante;NetoEstimado21;IVAEstimado21;Total");

        var inv = CultureInfo.InvariantCulture;
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue("desde", desdeDt);
            cmd.Parameters.AddWithValue("hasta", hastaExcl);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var fecha = r.GetDateTime(0).ToString("yyyy-MM-dd HH:mm");
                var id = r.GetInt64(1);
                var prov = EscaparCsv(r.GetString(2));
                var comp = EscaparCsv(r.GetString(3));
                var total = r.GetDecimal(4);
                var neto = Math.Round(total / 1.21m, 2);
                var iva = total - neto;
                sb.AppendLine($"{fecha};{id};{prov};{comp};{neto.ToString("0.00", inv)};{iva.ToString("0.00", inv)};{total.ToString("0.00", inv)}");
            }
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
