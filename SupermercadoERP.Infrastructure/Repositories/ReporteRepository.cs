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

    private static (DateTimeOffset DesdeUtc, DateTimeOffset HastaUtc) RangoLocalAUtc(DateOnly desde, DateOnly hasta)
    {
        var inicioLocal = desde.ToDateTime(TimeOnly.MinValue);
        var finLocal = hasta.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var desdeUtc = new DateTimeOffset(inicioLocal, TimeZoneInfo.Local.GetUtcOffset(inicioLocal)).ToUniversalTime();
        var hastaUtc = new DateTimeOffset(finLocal, TimeZoneInfo.Local.GetUtcOffset(finLocal)).ToUniversalTime();
        return (desdeUtc, hastaUtc);
    }

    public async Task<ResumenVentasDiarioDto> ObtenerResumenDiarioAsync(DateOnly fecha)
    {
        var (desde, hasta) = RangoLocalAUtc(fecha, fecha);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlResumen = """
            SELECT
                COUNT(*) FILTER (WHERE estado = 'COMPLETADA') AS cantidad_ventas,
                COUNT(*) FILTER (WHERE estado = 'ANULADA') AS cantidad_anuladas,
                COALESCE(SUM(total) FILTER (WHERE estado = 'COMPLETADA'), 0) AS total_bruto
            FROM ventas
            WHERE creado_en >= @desde AND creado_en < @hasta;
            """;

        int cantidadVentas = 0;
        int cantidadAnuladas = 0;
        decimal totalBruto = 0m;

        await using (var cmd = new NpgsqlCommand(sqlResumen, conn))
        {
            cmd.Parameters.AddWithValue("desde", desde);
            cmd.Parameters.AddWithValue("hasta", hasta);

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                cantidadVentas = reader.GetInt32(0);
                cantidadAnuladas = reader.GetInt32(1);
                totalBruto = reader.GetDecimal(2);
            }
        }

        decimal totalDevoluciones = 0m;
        const string sqlDevTotal = """
            SELECT COALESCE(SUM(d.total_reintegrado), 0)
            FROM devoluciones d
            INNER JOIN ventas v ON v.id = d.venta_id
            WHERE v.estado = 'COMPLETADA'
              AND d.creado_en >= @desde AND d.creado_en < @hasta;
            """;
        await using (var cmdDev = new NpgsqlCommand(sqlDevTotal, conn))
        {
            cmdDev.Parameters.AddWithValue("desde", desde);
            cmdDev.Parameters.AddWithValue("hasta", hasta);
            totalDevoluciones = Convert.ToDecimal(await cmdDev.ExecuteScalarAsync());
        }

        var totalVendidoNeto = totalBruto - totalDevoluciones;

        const string sqlMedios = """
            WITH ventas_mp AS (
                SELECT pg.medio_pago_id, COUNT(*) AS cantidad_pagos, COALESCE(SUM(pg.monto), 0) AS total_ventas
                FROM pagos pg
                INNER JOIN ventas v ON v.id = pg.venta_id
                WHERE v.estado = 'COMPLETADA'
                  AND v.creado_en >= @desde AND v.creado_en < @hasta
                GROUP BY pg.medio_pago_id
            ),
            dev_mp AS (
                SELECT medio_pago_id, COALESCE(SUM(monto), 0) AS total_devoluciones
                FROM (
                    SELECT d.medio_pago_id, (d.total_reintegrado - d.monto_descontado_cc) AS monto
                    FROM devoluciones d
                    INNER JOIN ventas v ON v.id = d.venta_id
                    WHERE v.estado = 'COMPLETADA'
                      AND d.creado_en >= @desde AND d.creado_en < @hasta
                      AND d.medio_pago_id <> 6
                      AND (d.total_reintegrado - d.monto_descontado_cc) > 0
                    UNION ALL
                    SELECT 6::SMALLINT AS medio_pago_id,
                           CASE WHEN d.medio_pago_id = 6 THEN d.total_reintegrado ELSE d.monto_descontado_cc END AS monto
                    FROM devoluciones d
                    INNER JOIN ventas v ON v.id = d.venta_id
                    WHERE v.estado = 'COMPLETADA'
                      AND d.creado_en >= @desde AND d.creado_en < @hasta
                      AND (d.medio_pago_id = 6 OR d.monto_descontado_cc > 0)
                ) sub
                GROUP BY medio_pago_id
            )
            SELECT mp.nombre,
                   COALESCE(vmp.cantidad_pagos, 0) AS cantidad_pagos,
                   COALESCE(vmp.total_ventas, 0) - COALESCE(dmp.total_devoluciones, 0) AS total_neto
            FROM medios_pago mp
            LEFT JOIN ventas_mp vmp ON vmp.medio_pago_id = mp.id
            LEFT JOIN dev_mp dmp ON dmp.medio_pago_id = mp.id
            WHERE vmp.medio_pago_id IS NOT NULL OR dmp.medio_pago_id IS NOT NULL
            ORDER BY total_neto DESC;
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

        return new ResumenVentasDiarioDto(fecha, cantidadVentas, cantidadAnuladas, totalVendidoNeto, porMedio, totalDevoluciones);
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
        var (desdeUtc, hastaUtc) = RangoLocalAUtc(desde, hasta);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var productos = new List<RentabilidadProductoDto>();
        decimal totalVentas = 0m;
        decimal totalCostos = 0m;

        const string sqlProd = """
            WITH movimientos AS (
                SELECT vd.producto_id,
                       vd.cantidad AS cantidad_neta,
                       ROUND(vd.subtotal * (CASE WHEN v.subtotal > 0 THEN v.total / v.subtotal ELSE 1 END), 2) AS venta_neta,
                       ROUND(vd.cantidad * vd.costo_unitario, 2) AS costo_neto
                FROM venta_detalles vd
                INNER JOIN ventas v ON v.id = vd.venta_id
                WHERE v.estado = 'COMPLETADA'
                  AND v.creado_en >= @desde
                  AND v.creado_en < @hasta

                UNION ALL

                SELECT dd.producto_id,
                       -dd.cantidad AS cantidad_neta,
                       -dd.monto_reintegrado AS venta_neta,
                       -ROUND(dd.cantidad * COALESCE(vd_c.costo_unit, NULLIF(p.costo_actual, 0), p.precio_costo, 0), 2) AS costo_neto
                FROM devolucion_detalles dd
                INNER JOIN devoluciones d ON d.id = dd.devolucion_id
                INNER JOIN ventas v ON v.id = d.venta_id
                INNER JOIN productos p ON p.id = dd.producto_id
                LEFT JOIN (
                    SELECT venta_id, producto_id, AVG(costo_unitario) AS costo_unit
                    FROM venta_detalles
                    GROUP BY venta_id, producto_id
                ) vd_c ON vd_c.venta_id = d.venta_id AND vd_c.producto_id = dd.producto_id
                WHERE v.estado = 'COMPLETADA'
                  AND d.creado_en >= @desde
                  AND d.creado_en < @hasta
            )
            SELECT p.id,
                   p.descripcion,
                   COALESCE(c.nombre, 'Sin categoría') AS categoria,
                   SUM(m.cantidad_neta) AS cantidad_vendida,
                   SUM(m.venta_neta) AS venta_total,
                   SUM(m.costo_neto) AS costo_total
            FROM movimientos m
            INNER JOIN productos p ON p.id = m.producto_id
            LEFT JOIN categorias c ON c.id = p.categoria_id
            GROUP BY p.id, p.descripcion, c.nombre
            ORDER BY (SUM(m.venta_neta) - SUM(m.costo_neto)) DESC;
            """;

        await using (var cmd = new NpgsqlCommand(sqlProd, conn))
        {
            cmd.Parameters.AddWithValue("desde", desdeUtc);
            cmd.Parameters.AddWithValue("hasta", hastaUtc);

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

        var categorias = productos
            .GroupBy(p => p.Categoria)
            .Select(g =>
            {
                var v = g.Sum(x => x.VentaTotal);
                var c = g.Sum(x => x.CostoTotal);
                var gan = v - c;
                var mar = v > 0m ? Math.Round((gan / v) * 100m, 2) : 0m;
                return new RentabilidadCategoriaDto(g.Key, v, c, gan, mar);
            })
            .OrderByDescending(c => c.Ganancia)
            .ToList();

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
        var (desdeUtc, hastaUtc) = RangoLocalAUtc(desde, hasta);
        var lista = new List<LibroIvaVentaItemDto>();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            WITH ventas_calc AS (
                SELECT v.creado_en,
                       v.id AS venta_id,
                       COALESCE(c.nombre, 'Consumidor Final') AS cliente,
                       ROUND(SUM(
                           CASE
                               WHEN COALESCE(vd.iva_porcentaje, 21) <= 0 THEN (vd.subtotal * CASE WHEN v.subtotal > 0 THEN v.total / v.subtotal ELSE 1 END)
                               ELSE (vd.subtotal * CASE WHEN v.subtotal > 0 THEN v.total / v.subtotal ELSE 1 END) / (1 + (COALESCE(vd.iva_porcentaje, 21) / 100.0))
                           END
                       ), 2) AS neto_calc,
                       ROUND(SUM(
                           CASE
                               WHEN COALESCE(vd.iva_porcentaje, 21) <= 0 THEN 0
                               ELSE (vd.subtotal * CASE WHEN v.subtotal > 0 THEN v.total / v.subtotal ELSE 1 END)
                                    - ((vd.subtotal * CASE WHEN v.subtotal > 0 THEN v.total / v.subtotal ELSE 1 END) / (1 + (COALESCE(vd.iva_porcentaje, 21) / 100.0)))
                           END
                       ), 2) AS iva_calc,
                       v.total AS total_doc,
                       'VENTA'::VARCHAR(20) AS tipo_comprobante
                FROM ventas v
                INNER JOIN venta_detalles vd ON vd.venta_id = v.id
                LEFT JOIN clientes c ON c.id = v.cliente_id
                WHERE v.estado = 'COMPLETADA'
                  AND v.creado_en >= @desde
                  AND v.creado_en < @hasta
                GROUP BY v.id, v.creado_en, c.nombre, v.total, v.subtotal

                UNION ALL

                SELECT d.creado_en,
                       d.venta_id,
                       COALESCE(c.nombre, 'Consumidor Final') AS cliente,
                       -ROUND(SUM(
                           CASE
                               WHEN COALESCE(vd_iva.iva_porcentaje, p.iva_porcentaje, 21) <= 0 THEN dd.monto_reintegrado
                               ELSE dd.monto_reintegrado / (1 + (COALESCE(vd_iva.iva_porcentaje, p.iva_porcentaje, 21) / 100.0))
                           END
                       ), 2) AS neto_calc,
                       -ROUND(SUM(
                           CASE
                               WHEN COALESCE(vd_iva.iva_porcentaje, p.iva_porcentaje, 21) <= 0 THEN 0
                               ELSE dd.monto_reintegrado
                                    - (dd.monto_reintegrado / (1 + (COALESCE(vd_iva.iva_porcentaje, p.iva_porcentaje, 21) / 100.0)))
                           END
                       ), 2) AS iva_calc,
                       -d.total_reintegrado AS total_doc,
                       'NOTA_CREDITO'::VARCHAR(20) AS tipo_comprobante
                FROM devoluciones d
                INNER JOIN devolucion_detalles dd ON dd.devolucion_id = d.id
                INNER JOIN ventas v ON v.id = d.venta_id
                INNER JOIN productos p ON p.id = dd.producto_id
                LEFT JOIN clientes c ON c.id = v.cliente_id
                LEFT JOIN (
                    SELECT venta_id, producto_id, MAX(iva_porcentaje) AS iva_porcentaje
                    FROM venta_detalles
                    GROUP BY venta_id, producto_id
                ) vd_iva ON vd_iva.venta_id = d.venta_id AND vd_iva.producto_id = dd.producto_id
                WHERE v.estado = 'COMPLETADA'
                  AND d.creado_en >= @desde
                  AND d.creado_en < @hasta
                GROUP BY d.id, d.creado_en, d.venta_id, c.nombre, d.total_reintegrado
            )
            SELECT creado_en,
                   venta_id,
                   cliente,
                   (total_doc - iva_calc) AS neto_gravado,
                   iva_calc AS iva_total,
                   total_doc AS total,
                   tipo_comprobante
            FROM ventas_calc
            ORDER BY creado_en ASC, venta_id ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("desde", desdeUtc);
        cmd.Parameters.AddWithValue("hasta", hastaUtc);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new LibroIvaVentaItemDto(
                r.GetDateTime(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetString(6)
            ));
        }

        return lista;
    }

    public async Task<List<LibroIvaCompraItemDto>> ObtenerLibroIvaComprasAsync(DateOnly desde, DateOnly hasta)
    {
        var (desdeUtc, hastaUtc) = RangoLocalAUtc(desde, hasta);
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
        cmd.Parameters.AddWithValue("desde", desdeUtc);
        cmd.Parameters.AddWithValue("hasta", hastaUtc);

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
