using Npgsql;
using NpgsqlTypes;
using SupermercadoERP.Application.Cajas;

namespace SupermercadoERP.Infrastructure.Repositories;

public partial class CajaRepository
{
    public async Task RegistrarHeartbeatAsync(HeartbeatTerminalRequestDto dto, long usuarioId, string? ipOrigen)
    {
        var suc = dto.SucursalId > 0 ? dto.SucursalId : 1;
        var num = dto.NumeroCaja > 0 ? dto.NumeroCaja : (short)1;
        var nombre = string.IsNullOrWhiteSpace(dto.Nombre) ? $"Caja {num}" : dto.Nombre.Trim();
        if (nombre.Length > 120) nombre = nombre[..120];
        var actualizarActividad = dto.HuboActividadReciente || dto.ItemsEnCarrito > 0;

        await using var conn = await _dataSourceOrConnAsync();
        const string sql = """
            INSERT INTO public.terminales_estado
                (sucursal_id, numero_caja, nombre, usuario_id, caja_id, en_vista_pos,
                 items_en_carrito, ventas_offline_pendientes, ultimo_heartbeat_en,
                 ultima_actividad_en, ip_origen, activo)
            VALUES
                (@suc, @num, @nom, @uid, @cid, @pos,
                 @items, @off, NOW(),
                 NOW(), @ip, TRUE)
            ON CONFLICT (sucursal_id, numero_caja) DO UPDATE SET
                nombre = EXCLUDED.nombre,
                usuario_id = EXCLUDED.usuario_id,
                caja_id = EXCLUDED.caja_id,
                en_vista_pos = EXCLUDED.en_vista_pos,
                items_en_carrito = EXCLUDED.items_en_carrito,
                ventas_offline_pendientes = EXCLUDED.ventas_offline_pendientes,
                ultimo_heartbeat_en = NOW(),
                ultima_actividad_en = CASE
                    WHEN @act THEN NOW()
                    WHEN terminales_estado.caja_id IS DISTINCT FROM EXCLUDED.caja_id THEN NOW()
                    ELSE terminales_estado.ultima_actividad_en
                END,
                ip_origen = COALESCE(EXCLUDED.ip_origen, terminales_estado.ip_origen),
                activo = TRUE;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("suc", suc);
        cmd.Parameters.AddWithValue("num", num);
        cmd.Parameters.AddWithValue("nom", nombre);
        cmd.Parameters.AddWithValue("uid", usuarioId);
        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Bigint) { Value = dto.CajaId.HasValue ? dto.CajaId.Value : DBNull.Value });
        cmd.Parameters.AddWithValue("pos", dto.EnVistaPos);
        cmd.Parameters.AddWithValue("items", Math.Max(0, dto.ItemsEnCarrito));
        cmd.Parameters.AddWithValue("off", Math.Max(0, dto.VentasOfflinePendientes));
        cmd.Parameters.AddWithValue("act", actualizarActividad);
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Varchar) { Value = string.IsNullOrWhiteSpace(ipOrigen) ? DBNull.Value : ipOrigen.Trim() });
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<EstadoCajaMonitorDto>> ObtenerMonitorCajasAsync(long sucursalId, MonitorCajaThresholds umbrales)
    {
        var suc = sucursalId > 0 ? sucursalId : 1;
        var uNorm = umbrales.Normalizar();
        var lista = new List<EstadoCajaMonitorDto>();

        await using var conn = await _dataSourceOrConnAsync();
        const string sql = """
            WITH abiertas AS (
                SELECT c.id, c.sucursal_id, c.numero_caja, c.usuario_id, c.abierta_en,
                       u.username AS caja_username, r.nombre AS caja_rol,
                       COALESCE((
                           SELECT COUNT(*)::int FROM public.ventas v
                           WHERE v.caja_id = c.id AND UPPER(COALESCE(v.estado, '')) <> 'ANULADA'
                       ), 0) AS tickets_turno,
                       (
                           SELECT MAX(v.creado_en) FROM public.ventas v
                           WHERE v.caja_id = c.id
                       ) AS ultima_venta_en,
                       (
                           c.monto_inicial
                           + COALESCE((
                               SELECT SUM(p.monto)
                               FROM public.ventas v
                               INNER JOIN public.pagos p ON p.venta_id = v.id
                               INNER JOIN public.medios_pago mp ON mp.id = p.medio_pago_id
                               WHERE v.caja_id = c.id
                                 AND UPPER(COALESCE(v.estado, '')) <> 'ANULADA'
                                 AND UPPER(mp.nombre) = 'EFECTIVO'
                           ), 0)
                           - COALESCE((
                               SELECT SUM(d.total_reintegrado - d.monto_descontado_cc)
                               FROM public.devoluciones d
                               INNER JOIN public.medios_pago mp ON mp.id = d.medio_pago_id
                               WHERE d.caja_id = c.id
                                 AND UPPER(mp.nombre) = 'EFECTIVO'
                                 AND (d.total_reintegrado - d.monto_descontado_cc) > 0
                           ), 0)
                           + COALESCE((
                               SELECT SUM(m.monto)
                               FROM public.movimientos_cuenta_corriente m
                               INNER JOIN public.medios_pago mp ON mp.id = m.medio_pago_id
                               WHERE m.caja_id = c.id
                                 AND m.tipo = 'PAGO'
                                 AND UPPER(mp.nombre) = 'EFECTIVO'
                           ), 0)
                           + COALESCE((
                               SELECT SUM(CASE WHEN mc.tipo = 'INGRESO' THEN mc.monto WHEN mc.tipo = 'EGRESO' THEN -mc.monto ELSE 0 END)
                               FROM public.movimientos_caja mc
                               WHERE mc.caja_id = c.id
                           ), 0)
                       ) AS efectivo_actual
                FROM public.cajas c
                LEFT JOIN public.usuarios u ON u.id = c.usuario_id
                LEFT JOIN public.roles r ON r.id = u.rol_id
                WHERE c.sucursal_id = @suc AND c.estado = 'ABIERTA'
            ),
            terminales AS (
                SELECT t.*, u.username AS term_username, r.nombre AS term_rol
                FROM public.terminales_estado t
                LEFT JOIN public.usuarios u ON u.id = t.usuario_id
                LEFT JOIN public.roles r ON r.id = u.rol_id
                WHERE t.sucursal_id = @suc AND t.activo = TRUE
            )
            SELECT
                NOW() AS ahora_servidor,
                COALESCE(t.sucursal_id, a.sucursal_id) AS sucursal_id,
                COALESCE(t.numero_caja, a.numero_caja) AS numero_caja,
                COALESCE(t.nombre, 'Caja ' || a.numero_caja::text) AS nombre,
                a.id AS caja_abierta_id,
                a.abierta_en,
                COALESCE(a.caja_username, t.term_username) AS usuario_actual,
                COALESCE(a.caja_rol, t.term_rol) AS usuario_rol,
                COALESCE(t.items_en_carrito, 0) AS items_en_carrito,
                COALESCE(a.tickets_turno, 0) AS tickets_turno,
                COALESCE(t.ventas_offline_pendientes, 0) AS ventas_offline_pendientes,
                t.ultimo_heartbeat_en,
                t.ultima_actividad_en,
                a.ultima_venta_en,
                t.ip_origen,
                COALESCE(a.efectivo_actual, 0) AS efectivo_actual
            FROM terminales t
            FULL OUTER JOIN abiertas a
                ON a.sucursal_id = t.sucursal_id AND a.numero_caja = t.numero_caja
            ORDER BY COALESCE(t.numero_caja, a.numero_caja) ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("suc", suc);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var ahora = r.GetFieldValue<DateTimeOffset>(0);
            var sucId = r.GetInt64(1);
            var numCaja = r.GetInt16(2);
            var nombre = r.GetString(3);
            long? cajaAbiertaId = r.IsDBNull(4) ? null : r.GetInt64(4);
            DateTimeOffset? abiertaEn = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5);
            var usuarioActual = r.IsDBNull(6) ? null : r.GetString(6);
            var usuarioRol = r.IsDBNull(7) ? null : r.GetString(7);
            var itemsCarrito = r.GetInt32(8);
            var ticketsTurno = r.GetInt32(9);
            var offlinePend = r.GetInt32(10);
            DateTimeOffset? ultHb = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11);
            DateTimeOffset? ultAct = r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12);
            DateTimeOffset? ultVenta = r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13);
            var ip = r.IsDBNull(14) ? null : r.GetString(14);
            var efectivoActual = r.IsDBNull(15) ? 0m : r.GetDecimal(15);

            var (estado, detalle, segHb, segAct) = MonitorCajaEvaluador.EvaluarEstado(
                ahora, cajaAbiertaId, abiertaEn, ultHb, ultAct, ultVenta,
                itemsCarrito, offlinePend, uNorm);

            var alertaRetiro = cajaAbiertaId.HasValue
                && uNorm.TopeEfectivoAlerta > 0m
                && efectivoActual >= uNorm.TopeEfectivoAlerta;

            lista.Add(new EstadoCajaMonitorDto(
                sucId, numCaja, nombre, estado,
                cajaAbiertaId, abiertaEn, usuarioActual, usuarioRol,
                itemsCarrito, ticketsTurno, offlinePend,
                ultHb, ultAct, ultVenta, segHb, segAct, ip, detalle,
                efectivoActual, alertaRetiro, uNorm.TopeEfectivoAlerta));
        }

        return lista;
    }

    public async Task<bool> DesactivarTerminalMonitorAsync(long sucursalId, short numeroCaja)
    {
        await using var conn = await _dataSourceOrConnAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.terminales_estado
            SET activo = FALSE
            WHERE sucursal_id = @suc AND numero_caja = @num;
            """, conn);
        cmd.Parameters.AddWithValue("suc", sucursalId > 0 ? sucursalId : 1);
        cmd.Parameters.AddWithValue("num", numeroCaja);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    private async Task<NpgsqlConnection> _dataSourceOrConnAsync()
    {
        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        return conn;
    }
}
