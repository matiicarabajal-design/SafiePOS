using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
[Authorize(Roles = "ADMIN")]
public class DashboardController : ControllerBase
{
    private readonly IConfiguration _config;
    public DashboardController(IConfiguration config) => _config = config;
    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

    [HttpGet("resumen")]
    public async Task<IActionResult> ObtenerResumen()
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();

        // Detectar dinámicamente la columna de fecha y estado/anulada en la tabla ventas
        var colsVentas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmdCols = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'ventas';", conn))
        await using (var rc = await cmdCols.ExecuteReaderAsync())
        {
            while (await rc.ReadAsync())
                colsVentas.Add(rc.GetString(0));
        }

        string? colFecha = new[] { "fecha_hora", "fecha_venta", "creado_en", "fecha", "created_at" }
            .FirstOrDefault(c => colsVentas.Contains(c));

        string filtroAnulada = colsVentas.Contains("anulada")
            ? " AND COALESCE(anulada, false) = false"
            : colsVentas.Contains("estado")
                ? " AND UPPER(COALESCE(estado, '')) <> 'ANULADA'"
                : string.Empty;

        string filtroFecha = colFecha is not null
            ? $"WHERE {colFecha} >= CURRENT_DATE{filtroAnulada}"
            : (string.IsNullOrEmpty(filtroAnulada) ? string.Empty : "WHERE 1=1" + filtroAnulada);

        // 1. Ventas de hoy y ticket promedio
        decimal ventasHoy = 0m;
        int cantidadVentasHoy = 0;
        var sqlVentas = $"SELECT COALESCE(SUM(total), 0), COUNT(*) FROM ventas {filtroFecha};";
        await using (var cmdV = new NpgsqlCommand(sqlVentas, conn))
        await using (var rv = await cmdV.ExecuteReaderAsync())
        {
            if (await rv.ReadAsync())
            {
                ventasHoy = rv.GetDecimal(0);
                cantidadVentasHoy = rv.GetInt32(1);
            }
        }

        var ticketPromedio = cantidadVentasHoy > 0
            ? Math.Round(ventasHoy / cantidadVentasHoy, 2, MidpointRounding.AwayFromZero)
            : 0m;

        // 2. Productos con stock bajo
        int stockBajo = 0;
        const string sqlStock = """
            SELECT COUNT(*)
            FROM productos p
            LEFT JOIN stock s ON s.producto_id = p.id AND s.sucursal_id = 1
            WHERE p.activo = true
              AND p.stock_minimo > 0
              AND COALESCE(s.cantidad, 0) <= p.stock_minimo;
            """;
        await using (var cmdS = new NpgsqlCommand(sqlStock, conn))
        {
            var res = await cmdS.ExecuteScalarAsync();
            if (res is not null && res != DBNull.Value)
                stockBajo = Convert.ToInt32(res);
        }

        // 3. Lotes por vencer / vencidos según configuración
        int diasAlerta = 30;
        try
        {
            await using var cmdD = new NpgsqlCommand(
                "SELECT dias_alerta_vencimiento FROM public.configuracion_alertas WHERE id = 1;", conn);
            var d = await cmdD.ExecuteScalarAsync();
            if (d is not null && d != DBNull.Value)
                diasAlerta = Math.Clamp(Convert.ToInt32(d), 1, 365);
        }
        catch { /* usa 30 por defecto */ }

        int lotesPorVencer = 0;
        int lotesVencidos = 0;
        const string sqlLotes = """
            SELECT
                COUNT(*) FILTER (WHERE fecha_vencimiento >= CURRENT_DATE),
                COUNT(*) FILTER (WHERE fecha_vencimiento < CURRENT_DATE)
            FROM public.lotes_productos
            WHERE activo = TRUE
              AND cantidad_actual > 0
              AND fecha_vencimiento <= CURRENT_DATE + (@dias * INTERVAL '1 day');
            """;
        try
        {
            await using var cmdL = new NpgsqlCommand(sqlLotes, conn);
            cmdL.Parameters.AddWithValue("dias", diasAlerta);
            await using var rl = await cmdL.ExecuteReaderAsync();
            if (await rl.ReadAsync())
            {
                lotesPorVencer = rl.GetInt32(0);
                lotesVencidos = rl.GetInt32(1);
            }
        }
        catch { /* tabla lotes puede no tener registros */ }

        return Ok(new
        {
            ventasHoy,
            cantidadVentasHoy,
            ticketPromedio,
            stockBajo,
            lotesPorVencer,
            lotesVencidos,
            diasAlerta
        });
    }
}
