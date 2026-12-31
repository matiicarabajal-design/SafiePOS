using Npgsql;
using SupermercadoERP.Application.Auditoria;

namespace SupermercadoERP.Infrastructure.Repositories;

public class AuditoriaRepository : IAuditoriaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public AuditoriaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    private static readonly string[] AccionesAntifraude =
    [
        "QUITAR_ITEM_CARRITO",
        "VACIAR_CARRITO",
        "ABRIR_CAJON_MANUAL",
        "AUTORIZACION_SUPERVISOR",
        "PIN_SUPERVISOR_FALLIDO",
        "ANULAR_VENTA",
        "DEVOLUCION_VENTA",
        "DIFERENCIA_ARQUEO_CAJA",
        "EGRESO_CAJA_MANUAL",
        "DESCUENTO_ALTO_VENTA",
        "BAJA_PRECIO_PRODUCTO",
        "BAJA_PRODUCTO",
        "AJUSTE_STOCK_NEGATIVO",
        "AJUSTE_CREDITO_CLIENTE",
        "VENTA_STOCK_NEGATIVO",
        "LOGIN_FALLIDO",
        "LOGIN_BLOQUEADO"
    ];

    public async Task<AuditoriaResumenHoyDto> ObtenerResumenHoyAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT
                COUNT(*) FILTER (WHERE accion = 'QUITAR_ITEM_CARRITO') AS items_quitados,
                COUNT(*) FILTER (WHERE accion = 'ABRIR_CAJON_MANUAL') AS aperturas_cajon,
                COUNT(*) FILTER (WHERE accion = 'AUTORIZACION_SUPERVISOR') AS autorizaciones_pin,
                COUNT(*) FILTER (WHERE accion = 'PIN_SUPERVISOR_FALLIDO') AS pins_fallidos,
                COUNT(*) FILTER (WHERE accion = 'ANULAR_VENTA') AS anulaciones,
                COUNT(*) FILTER (WHERE accion = 'DEVOLUCION_VENTA') AS devoluciones,
                COUNT(*) FILTER (WHERE accion = 'DIFERENCIA_ARQUEO_CAJA') AS diferencias_arqueo,
                COUNT(*) FILTER (WHERE accion = 'EGRESO_CAJA_MANUAL') AS egresos_caja,
                COUNT(*) FILTER (WHERE accion = 'DESCUENTO_ALTO_VENTA') AS descuentos_altos,
                COUNT(*) FILTER (WHERE accion = 'BAJA_PRECIO_PRODUCTO') AS bajas_precio,
                COUNT(*) FILTER (WHERE accion = 'AJUSTE_STOCK_NEGATIVO') AS ajustes_stock_neg,
                COUNT(*) FILTER (WHERE accion = 'AJUSTE_CREDITO_CLIENTE') AS ajustes_credito_cli,
                COUNT(*) FILTER (WHERE accion = 'VACIAR_CARRITO') AS carritos_vaciados,
                COUNT(*) FILTER (WHERE accion IN ('LOGIN_FALLIDO', 'LOGIN_BLOQUEADO')) AS logins_fallidos,
                COUNT(*) FILTER (WHERE accion = 'VENTA_STOCK_NEGATIVO') AS ventas_stock_neg
            FROM public.auditoria_eventos
            WHERE creado_en::date = CURRENT_DATE;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
        {
            return new AuditoriaResumenHoyDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetInt64(3),
                r.GetInt64(4),
                r.GetInt64(5),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetInt64(8),
                r.GetInt64(9),
                r.GetInt64(10),
                r.GetInt64(11),
                r.GetInt64(12),
                r.GetInt64(13),
                r.GetInt64(14)
            );
        }

        return new AuditoriaResumenHoyDto(0, 0, 0, 0);
    }

    public async Task<List<AuditoriaEventoDto>> ListarAsync(int limite = 100, string? accion = null, string? buscar = null)
    {
        var lista = new List<AuditoriaEventoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();

        var accNorm = string.IsNullOrWhiteSpace(accion) ? null : accion.Trim().ToUpperInvariant();
        var esGrupoAntifraude = string.Equals(accNorm, "ANTIFRAUDE", StringComparison.Ordinal);
        var filtroBuscar = string.IsNullOrWhiteSpace(buscar) ? null : $"%{buscar.Trim()}%";

        var sql = esGrupoAntifraude
            ? """
              SELECT id, usuario_nombre, terminal_nombre, accion, entidad, entidad_id, detalle, ip_origen, creado_en
              FROM public.auditoria_eventos
              WHERE accion = ANY(@acciones_af)
                AND (@q IS NULL OR usuario_nombre ILIKE @q OR COALESCE(detalle, '') ILIKE @q OR COALESCE(terminal_nombre, '') ILIKE @q OR COALESCE(entidad_id, '') ILIKE @q OR COALESCE(ip_origen, '') ILIKE @q)
              ORDER BY id DESC
              LIMIT @lim;
              """
            : """
              SELECT id, usuario_nombre, terminal_nombre, accion, entidad, entidad_id, detalle, ip_origen, creado_en
              FROM public.auditoria_eventos
              WHERE (@acc IS NULL OR accion = @acc)
                AND (@q IS NULL OR usuario_nombre ILIKE @q OR COALESCE(detalle, '') ILIKE @q OR COALESCE(terminal_nombre, '') ILIKE @q OR COALESCE(entidad_id, '') ILIKE @q OR COALESCE(ip_origen, '') ILIKE @q)
              ORDER BY id DESC
              LIMIT @lim;
              """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        if (esGrupoAntifraude)
            cmd.Parameters.AddWithValue("acciones_af", AccionesAntifraude);
        else
            cmd.Parameters.Add("acc", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)accNorm ?? DBNull.Value;

        cmd.Parameters.Add("q", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)filtroBuscar ?? DBNull.Value;
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 500));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new AuditoriaEventoDto(
                r.GetInt64(0),
                r.GetString(1),
                r.IsDBNull(2) ? "" : r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.IsDBNull(5) ? "" : r.GetString(5),
                r.IsDBNull(6) ? "" : r.GetString(6),
                r.IsDBNull(7) ? "" : r.GetString(7),
                r.GetDateTime(8)
            ));
        }

        return lista;
    }
}
