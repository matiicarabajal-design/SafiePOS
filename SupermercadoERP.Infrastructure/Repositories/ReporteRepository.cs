using Npgsql;
using SupermercadoERP.Application.Reportes;

namespace SupermercadoERP.Infrastructure.Repositories;

public class ReporteRepository : IReporteRepository
{
    private readonly string _connectionString;

    public ReporteRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<ResumenVentasDiarioDto> ObtenerResumenDiarioAsync(DateOnly fecha)
    {
        var inicioLocal = fecha.ToDateTime(TimeOnly.MinValue);
        var desde = new DateTimeOffset(inicioLocal, TimeZoneInfo.Local.GetUtcOffset(inicioLocal)).ToUniversalTime();
        var hasta = desde.AddDays(1);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlResumen = """
            SELECT
                COUNT(*) FILTER (WHERE estado = 'COMPLETADA') AS cantidad_ventas,
                COUNT(*) FILTER (WHERE estado = 'ANULADA') AS cantidad_anuladas,
                COALESCE(SUM(total) FILTER (WHERE estado = 'COMPLETADA'), 0) AS total_vendido
            FROM ventas
            WHERE creado_en >= @desde AND creado_en < @hasta;
            """;

        int cantidadVentas = 0;
        int cantidadAnuladas = 0;
        decimal totalVendido = 0;

        await using (var cmd = new NpgsqlCommand(sqlResumen, conn))
        {
            cmd.Parameters.AddWithValue("desde", desde);
            cmd.Parameters.AddWithValue("hasta", hasta);

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                cantidadVentas = reader.GetInt32(0);
                cantidadAnuladas = reader.GetInt32(1);
                totalVendido = reader.GetDecimal(2);
            }
        }

        const string sqlMedios = """
            SELECT mp.nombre, COUNT(*) AS cantidad_pagos, COALESCE(SUM(pg.monto), 0) AS total
            FROM pagos pg
            INNER JOIN ventas v ON v.id = pg.venta_id
            INNER JOIN medios_pago mp ON mp.id = pg.medio_pago_id
            WHERE v.estado = 'COMPLETADA'
              AND v.creado_en >= @desde AND v.creado_en < @hasta
            GROUP BY mp.nombre
            ORDER BY total DESC;
            """;

        var porMedio = new List<VentaPorMedioPagoDto>();
        await using (var cmdMedios = new NpgsqlCommand(sqlMedios, conn))
        {
            cmdMedios.Parameters.AddWithValue("desde", desde);
            cmdMedios.Parameters.AddWithValue("hasta", hasta);

            await using var reader = await cmdMedios.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                porMedio.Add(new VentaPorMedioPagoDto(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.GetDecimal(2)
                ));
            }
        }

        return new ResumenVentasDiarioDto(fecha, cantidadVentas, cantidadAnuladas, totalVendido, porMedio);
    }

    public async Task<List<StockBajoDto>> ObtenerStockBajoAsync(long sucursalId = 1, bool incluirSinMinimo = false)
    {
        var lista = new List<StockBajoDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT p.id,
                   p.codigo_barras,
                   p.descripcion,
                   COALESCE(s.cantidad, 0) AS cantidad_actual,
                   p.stock_minimo,
                   GREATEST(p.stock_minimo - COALESCE(s.cantidad, 0), 0) AS faltante,
                   COALESCE(ult.costo_unitario, GREATEST(p.costo_actual, p.precio_costo), 0) AS ultimo_costo,
                   ult.proveedor_id,
                   ult.razon_social
            FROM productos p
            LEFT JOIN stock s ON s.producto_id = p.id AND s.sucursal_id = @sucursal_id
            LEFT JOIN LATERAL (
                SELECT c.proveedor_id, pr.razon_social, cd.costo_unitario
                FROM compra_detalles cd
                INNER JOIN compras c ON c.id = cd.compra_id
                INNER JOIN proveedores pr ON pr.id = c.proveedor_id
                WHERE cd.producto_id = p.id
                ORDER BY c.creado_en DESC, cd.id DESC
                LIMIT 1
            ) ult ON true
            WHERE p.activo = true
              AND (
                  (p.stock_minimo > 0 AND COALESCE(s.cantidad, 0) <= p.stock_minimo)
                  OR (@incluir_sin_minimo = true AND COALESCE(s.cantidad, 0) <= 0)
              )
            ORDER BY (p.stock_minimo - COALESCE(s.cantidad, 0)) DESC,
                     COALESCE(s.cantidad, 0) ASC,
                     p.descripcion ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("sucursal_id", sucursalId);
        cmd.Parameters.AddWithValue("incluir_sin_minimo", incluirSinMinimo);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lista.Add(new StockBajoDto(
                ProductoId: reader.GetInt64(0),
                CodigoBarras: reader.IsDBNull(1) ? null : reader.GetString(1),
                Descripcion: reader.GetString(2),
                CantidadActual: reader.GetDecimal(3),
                StockMinimo: reader.GetDecimal(4),
                Faltante: reader.GetDecimal(5),
                UltimoCosto: reader.GetDecimal(6),
                UltimoProveedorId: reader.IsDBNull(7) ? null : reader.GetInt64(7),
                UltimoProveedorNombre: reader.IsDBNull(8) ? null : reader.GetString(8)
            ));
        }

        return lista;
    }

    public async Task<RentabilidadResumenDto> ObtenerRentabilidadAsync(DateOnly desde, DateOnly hasta)
    {
        var desdeDt = desde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = hasta.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var productos = new List<RentabilidadProductoDto>();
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

                productos.Add(new RentabilidadProductoDto(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetDecimal(3),
                    venta,
                    costo,
                    ganancia,
                    margen
                ));
            }
        }

        var categorias = new List<RentabilidadCategoriaDto>();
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

                categorias.Add(new RentabilidadCategoriaDto(
                    r.GetString(0),
                    venta,
                    costo,
                    ganancia,
                    margen
                ));
            }
        }

        var gananciaTotal = totalVentas - totalCostos;
        var margenGlobal = totalVentas > 0m ? Math.Round((gananciaTotal / totalVentas) * 100m, 2) : 0m;

        return new RentabilidadResumenDto(
            desde,
            hasta,
            totalVentas,
            totalCostos,
            gananciaTotal,
            margenGlobal,
            productos,
            categorias
        );
    }

    public async Task<List<LibroIvaVentaItemDto>> ObtenerLibroIvaVentasAsync(DateOnly desde, DateOnly hasta)
    {
        var desdeDt = desde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = hasta.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var lista = new List<LibroIvaVentaItemDto>();

        await using var conn = new NpgsqlConnection(_connectionString);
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

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("desde", desdeDt);
        cmd.Parameters.AddWithValue("hasta", hastaExcl);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new LibroIvaVentaItemDto(
                r.GetDateTime(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5)
            ));
        }

        return lista;
    }

    public async Task<List<LibroIvaCompraItemDto>> ObtenerLibroIvaComprasAsync(DateOnly desde, DateOnly hasta)
    {
        var desdeDt = desde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = hasta.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var lista = new List<LibroIvaCompraItemDto>();

        await using var conn = new NpgsqlConnection(_connectionString);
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

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("desde", desdeDt);
        cmd.Parameters.AddWithValue("hasta", hastaExcl);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new LibroIvaCompraItemDto(
                r.GetDateTime(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4)
            ));
        }

        return lista;
    }
}
