using Npgsql;
using SupermercadoERP.Application.Dashboard;

namespace SupermercadoERP.Infrastructure.Repositories;

public class DashboardRepository : IDashboardRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public DashboardRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<DashboardResumenDto> ObtenerResumenAsync(long sucursalId = 1)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        // 1. Ventas de hoy y ticket promedio
        decimal ventasHoy = 0m;
        int cantidadVentasHoy = 0;
        const string sqlVentas = """
            SELECT COALESCE(SUM(total), 0), COUNT(*)::int
            FROM public.ventas
            WHERE creado_en >= CURRENT_DATE
              AND UPPER(COALESCE(estado, '')) <> 'ANULADA';
            """;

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
            SELECT COUNT(*)::int
            FROM public.productos p
            LEFT JOIN public.stock s ON s.producto_id = p.id AND s.sucursal_id = @sucursal_id
            WHERE p.activo = true
              AND p.stock_minimo > 0
              AND COALESCE(s.cantidad, 0) <= p.stock_minimo;
            """;
        await using (var cmdS = new NpgsqlCommand(sqlStock, conn))
        {
            cmdS.Parameters.AddWithValue("sucursal_id", sucursalId > 0 ? sucursalId : 1);
            var res = await cmdS.ExecuteScalarAsync();
            if (res is not null && res != DBNull.Value)
                stockBajo = Convert.ToInt32(res);
        }

        // 3. Lotes por vencer / vencidos según configuración
        int diasAlerta = 30;
        await using (var cmdD = new NpgsqlCommand(
            "SELECT dias_alerta_vencimiento FROM public.configuracion_alertas WHERE id = 1;", conn))
        {
            var d = await cmdD.ExecuteScalarAsync();
            if (d is not null && d != DBNull.Value)
                diasAlerta = Math.Clamp(Convert.ToInt32(d), 1, 365);
        }

        int lotesPorVencer = 0;
        int lotesVencidos = 0;
        const string sqlLotes = """
            SELECT
                COUNT(*) FILTER (WHERE fecha_vencimiento >= CURRENT_DATE)::int,
                COUNT(*) FILTER (WHERE fecha_vencimiento < CURRENT_DATE)::int
            FROM public.lotes_productos
            WHERE activo = TRUE
              AND cantidad_actual > 0
              AND fecha_vencimiento <= CURRENT_DATE + (@dias * INTERVAL '1 day');
            """;
        await using (var cmdL = new NpgsqlCommand(sqlLotes, conn))
        {
            cmdL.Parameters.AddWithValue("dias", diasAlerta);
            await using var rl = await cmdL.ExecuteReaderAsync();
            if (await rl.ReadAsync())
            {
                lotesPorVencer = rl.GetInt32(0);
                lotesVencidos = rl.GetInt32(1);
            }
        }

        return new DashboardResumenDto(
            ventasHoy,
            cantidadVentasHoy,
            ticketPromedio,
            stockBajo,
            lotesPorVencer,
            lotesVencidos,
            diasAlerta
        );
    }

    public async Task<ResumenOperativoDto> ObtenerResumenOperativoAsync(long sucursalId = 1)
    {
        var suc = sucursalId > 0 ? sucursalId : 1;
        await using var conn = await _dataSource.OpenConnectionAsync();

        int cajasAbiertas = 0;
        await using (var cmdC = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.cajas WHERE sucursal_id = @suc AND estado = 'ABIERTA';", conn))
        {
            cmdC.Parameters.AddWithValue("suc", suc);
            var res = await cmdC.ExecuteScalarAsync();
            if (res is not null && res != DBNull.Value)
                cajasAbiertas = Convert.ToInt32(res);
        }

        int stockBajo = 0;
        await using (var cmdS = new NpgsqlCommand("""
            SELECT COUNT(*)::int
            FROM public.productos p
            LEFT JOIN public.stock s ON s.producto_id = p.id AND s.sucursal_id = @suc
            WHERE p.activo = true
              AND p.stock_minimo > 0
              AND COALESCE(s.cantidad, 0) <= p.stock_minimo;
            """, conn))
        {
            cmdS.Parameters.AddWithValue("suc", suc);
            var res = await cmdS.ExecuteScalarAsync();
            if (res is not null && res != DBNull.Value)
                stockBajo = Convert.ToInt32(res);
        }

        int diasAlerta = 30;
        await using (var cmdD = new NpgsqlCommand(
            "SELECT dias_alerta_vencimiento FROM public.configuracion_alertas WHERE id = 1;", conn))
        {
            var d = await cmdD.ExecuteScalarAsync();
            if (d is not null && d != DBNull.Value)
                diasAlerta = Math.Clamp(Convert.ToInt32(d), 1, 365);
        }

        int lotesPorVencer = 0;
        int lotesVencidos = 0;
        await using (var cmdL = new NpgsqlCommand("""
            SELECT
                COUNT(*) FILTER (WHERE fecha_vencimiento >= CURRENT_DATE)::int,
                COUNT(*) FILTER (WHERE fecha_vencimiento < CURRENT_DATE)::int
            FROM public.lotes_productos
            WHERE activo = TRUE
              AND cantidad_actual > 0
              AND fecha_vencimiento <= CURRENT_DATE + (@dias * INTERVAL '1 day');
            """, conn))
        {
            cmdL.Parameters.AddWithValue("dias", diasAlerta);
            await using var rl = await cmdL.ExecuteReaderAsync();
            if (await rl.ReadAsync())
            {
                lotesPorVencer = rl.GetInt32(0);
                lotesVencidos = rl.GetInt32(1);
            }
        }

        int contracargosPend = 0;
        await using (var cmdCc = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.contracargos_pendientes WHERE estado = 'PENDIENTE';", conn))
        {
            var res = await cmdCc.ExecuteScalarAsync();
            if (res is not null && res != DBNull.Value)
                contracargosPend = Convert.ToInt32(res);
        }

        return new ResumenOperativoDto(
            cajasAbiertas,
            stockBajo,
            lotesPorVencer,
            lotesVencidos,
            diasAlerta,
            contracargosPend);
    }
}
