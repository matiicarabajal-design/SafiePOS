using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using SupermercadoERP.Application.Common;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Application.Inventario;
using SupermercadoERP.Application.Ventas;

namespace SupermercadoERP.Infrastructure.Repositories;

public class VentaRepository : IVentaRepository
{
    private const short MedioPagoCuentaCorriente = 6;
    private readonly string _connectionString;

    public VentaRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    public static string CalcularHuellaIdempotencia(RegistrarVentaDto dto)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(256);
        sb.Append("v1|")
          .Append(dto.SucursalId.ToString(inv)).Append('|')
          .Append(dto.CajaId.ToString(inv)).Append('|')
          .Append(dto.UsuarioId.ToString(inv)).Append('|')
          .Append(dto.ClienteId?.ToString(inv) ?? "null").Append('|')
          .Append(dto.ListaPrecioId?.ToString(inv) ?? "null").Append('|')
          .Append(Math.Round(dto.Descuento, 2, MidpointRounding.AwayFromZero).ToString("0.00", inv))
          .Append("|items:");

        foreach (var item in dto.Items
            .Select(i => (
                i.ProductoId,
                Cantidad: Math.Round(i.Cantidad, 3, MidpointRounding.AwayFromZero),
                Descuento: Math.Round(i.Descuento, 2, MidpointRounding.AwayFromZero)))
            .OrderBy(i => i.ProductoId)
            .ThenBy(i => i.Cantidad)
            .ThenBy(i => i.Descuento))
        {
            sb.Append(item.ProductoId.ToString(inv)).Append(':')
              .Append(item.Cantidad.ToString("0.000", inv)).Append(':')
              .Append(item.Descuento.ToString("0.00", inv)).Append(';');
        }

        sb.Append("|pagos:");
        foreach (var pago in dto.Pagos
            .Select(p => (
                p.MedioPagoId,
                Monto: Math.Round(p.Monto, 2, MidpointRounding.AwayFromZero),
                TarjetaId: p.TarjetaId ?? 0L,
                Referencia: (p.Referencia ?? string.Empty).Trim()))
            .OrderBy(p => p.MedioPagoId)
            .ThenBy(p => p.TarjetaId)
            .ThenBy(p => p.Referencia, StringComparer.Ordinal)
            .ThenBy(p => p.Monto))
        {
            sb.Append(pago.MedioPagoId.ToString(inv)).Append(':')
              .Append(pago.Monto.ToString("0.00", inv)).Append(':')
              .Append(pago.TarjetaId.ToString(inv)).Append(':')
              .Append(pago.Referencia).Append(';');
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hashBytes);
    }

    public async Task<RegistrarVentaResultadoDto?> ObtenerPorIdempotencyKeyAsync(Guid idempotencyKey)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT id, subtotal, total, COALESCE(vuelto, 0)
            FROM ventas
            WHERE idempotency_key = @key;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return null;

        return new RegistrarVentaResultadoDto(
            r.GetInt64(0),
            r.GetDecimal(1),
            r.GetDecimal(2),
            r.GetDecimal(3));
    }

    public async Task<List<VentaResumenDto>> ObtenerRecientesAsync(int limite = 50)
    {
        var pag = await BuscarAsync(new BuscarVentasFiltroDto(Page: 1, PageSize: Math.Clamp(limite, 1, 200)));
        return pag.Items;
    }

    public async Task<ResultadoPaginadoDto<VentaResumenDto>> BuscarAsync(BuscarVentasFiltroDto filtro)
    {
        var page = Math.Max(1, filtro.Page);
        var pageSize = Math.Clamp(filtro.PageSize, 1, 200);
        var offset = (page - 1) * pageSize;

        var q = (filtro.Busqueda ?? string.Empty).Trim();
        var tienePrefijoHash = q.StartsWith('#');
        var qSinHash = tienePrefijoHash ? q[1..].Trim() : q;
        long? idExacto = long.TryParse(qSinHash, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedId)
            ? parsedId
            : null;
        var soloPorId = tienePrefijoHash && idExacto.HasValue;
        var qLike = (soloPorId || string.IsNullOrWhiteSpace(qSinHash)) ? null : $"%{qSinHash}%";

        DateTimeOffset? desdeUtc = null;
        if (filtro.Desde.HasValue)
        {
            var ini = filtro.Desde.Value.ToDateTime(TimeOnly.MinValue);
            desdeUtc = new DateTimeOffset(ini, TimeZoneInfo.Local.GetUtcOffset(ini)).ToUniversalTime();
        }

        DateTimeOffset? hastaUtc = null;
        if (filtro.Hasta.HasValue)
        {
            var fin = filtro.Hasta.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
            hastaUtc = new DateTimeOffset(fin, TimeZoneInfo.Local.GetUtcOffset(fin)).ToUniversalTime();
        }

        var estado = string.IsNullOrWhiteSpace(filtro.Estado) || filtro.Estado.Equals("TODOS", StringComparison.OrdinalIgnoreCase)
            ? null
            : filtro.Estado.Trim().ToUpperInvariant();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string whereClause = """
            WHERE (@desde IS NULL OR v.creado_en >= @desde)
              AND (@hasta IS NULL OR v.creado_en < @hasta)
              AND (@estado IS NULL OR v.estado = @estado)
              AND (@cliente_id IS NULL OR v.cliente_id = @cliente_id)
              AND (@medio_id IS NULL OR EXISTS (
                    SELECT 1 FROM pagos p2 WHERE p2.venta_id = v.id AND p2.medio_pago_id = @medio_id
                  ))
              AND (
                    (@q_like IS NULL AND @id_exacto IS NULL)
                    OR (@id_exacto IS NOT NULL AND v.id = @id_exacto)
                    OR (@q_like IS NOT NULL AND (CAST(v.id AS TEXT) ILIKE @q_like OR COALESCE(c.nombre, 'Consumidor Final') ILIKE @q_like))
                  )
            """;

        void AgregarParametros(NpgsqlCommand cmd)
        {
            cmd.Parameters.Add(new NpgsqlParameter("desde", NpgsqlDbType.TimestampTz) { Value = (object?)desdeUtc ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("hasta", NpgsqlDbType.TimestampTz) { Value = (object?)hastaUtc ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("estado", NpgsqlDbType.Varchar) { Value = (object?)estado ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("cliente_id", NpgsqlDbType.Bigint) { Value = (object?)filtro.ClienteId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("medio_id", NpgsqlDbType.Smallint) { Value = (object?)filtro.MedioPagoId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("q_like", NpgsqlDbType.Varchar) { Value = (object?)qLike ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("id_exacto", NpgsqlDbType.Bigint) { Value = (object?)idExacto ?? DBNull.Value });
        }

        int totalRegistros;
        var sqlCount = $"""
            SELECT COUNT(*)
            FROM ventas v
            LEFT JOIN clientes c ON c.id = v.cliente_id
            {whereClause};
            """;
        await using (var cmdCount = new NpgsqlCommand(sqlCount, conn))
        {
            AgregarParametros(cmdCount);
            totalRegistros = Convert.ToInt32(await cmdCount.ExecuteScalarAsync());
        }

        var lista = new List<VentaResumenDto>();
        var sqlItems = $"""
            SELECT v.id, v.sucursal_id, v.caja_id, v.usuario_id, v.subtotal, v.descuento, v.total,
                   v.estado, v.creado_en,
                   COALESCE(c.nombre, 'Consumidor Final') AS cliente_nombre,
                   COALESCE((
                       SELECT STRING_AGG(DISTINCT mp.nombre, ' + ' ORDER BY mp.nombre)
                       FROM pagos pg
                       INNER JOIN medios_pago mp ON mp.id = pg.medio_pago_id
                       WHERE pg.venta_id = v.id
                   ), '') AS medios_resumen
            FROM ventas v
            LEFT JOIN clientes c ON c.id = v.cliente_id
            {whereClause}
            ORDER BY v.id DESC
            LIMIT @limit OFFSET @offset;
            """;

        await using (var cmdItems = new NpgsqlCommand(sqlItems, conn))
        {
            AgregarParametros(cmdItems);
            cmdItems.Parameters.AddWithValue("limit", pageSize);
            cmdItems.Parameters.AddWithValue("offset", offset);

            await using var reader = await cmdItems.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                lista.Add(new VentaResumenDto(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetDecimal(4),
                    reader.GetDecimal(5),
                    reader.GetDecimal(6),
                    reader.GetString(7),
                    reader.GetFieldValue<DateTimeOffset>(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10)
                ));
            }
        }

        return new ResultadoPaginadoDto<VentaResumenDto>(lista, totalRegistros, page, pageSize);
    }

    public async Task<VentaDetalleDto?> ObtenerPorIdAsync(long id)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlVenta = """
            SELECT v.id, v.sucursal_id, v.caja_id, v.usuario_id, v.subtotal, v.descuento, v.total,
                   v.estado, v.estado_fiscal, v.creado_en,
                   v.motivo_anulacion, v.anulada_en, ua.username,
                   COALESCE((SELECT SUM(d.total_reintegrado) FROM devoluciones d WHERE d.venta_id = v.id), 0) AS total_devuelto,
                   v.cliente_id,
                   c.nombre
            FROM ventas v
            LEFT JOIN usuarios ua ON ua.id = v.anulada_por
            LEFT JOIN clientes c ON c.id = v.cliente_id
            WHERE v.id = @id;
            """;

        await using var cmdVenta = new NpgsqlCommand(sqlVenta, conn);
        cmdVenta.Parameters.AddWithValue("id", id);

        await using var reader = await cmdVenta.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        var ventaId = reader.GetInt64(0);
        var sucursalId = reader.GetInt64(1);
        var cajaId = reader.GetInt64(2);
        var usuarioId = reader.GetInt64(3);
        var subtotal = reader.GetDecimal(4);
        var descuento = reader.GetDecimal(5);
        var total = reader.GetDecimal(6);
        var estado = reader.GetString(7);
        var estadoFiscal = reader.GetString(8);
        var creadoEn = reader.GetFieldValue<DateTimeOffset>(9);
        var motivoAnulacion = reader.IsDBNull(10) ? null : reader.GetString(10);
        DateTimeOffset? anuladaEn = reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11);
        var anuladaPorUsuario = reader.IsDBNull(12) ? null : reader.GetString(12);
        var totalDevuelto = reader.GetDecimal(13);
        long? clienteId = reader.IsDBNull(14) ? null : reader.GetInt64(14);
        var clienteNombre = reader.IsDBNull(15) ? null : reader.GetString(15);
        await reader.CloseAsync();

        var items = new List<VentaItemDetalleDto>();
        const string sqlItems = """
            SELECT vd.producto_id,
                   p.descripcion,
                   vd.cantidad,
                   vd.precio_unitario,
                   vd.subtotal,
                   vd.descuento,
                   COALESCE(dev.cantidad_devuelta, 0)
            FROM venta_detalles vd
            INNER JOIN productos p ON p.id = vd.producto_id
            LEFT JOIN (
                SELECT dd.producto_id, SUM(dd.cantidad) AS cantidad_devuelta
                FROM devolucion_detalles dd
                INNER JOIN devoluciones d ON d.id = dd.devolucion_id
                WHERE d.venta_id = @venta_id
                GROUP BY dd.producto_id
            ) dev ON dev.producto_id = vd.producto_id
            WHERE vd.venta_id = @venta_id
            ORDER BY vd.id;
            """;

        await using (var cmdItems = new NpgsqlCommand(sqlItems, conn))
        {
            cmdItems.Parameters.AddWithValue("venta_id", id);
            await using var rItems = await cmdItems.ExecuteReaderAsync();
            while (await rItems.ReadAsync())
            {
                items.Add(new VentaItemDetalleDto(
                    rItems.GetInt64(0),
                    rItems.GetString(1),
                    rItems.GetDecimal(2),
                    rItems.GetDecimal(3),
                    rItems.GetDecimal(4),
                    rItems.GetDecimal(5),
                    rItems.GetDecimal(6)
                ));
            }
        }

        var pagos = new List<VentaPagoDetalleDto>();
        const string sqlPagos = """
            SELECT pg.medio_pago_id, mp.nombre, pg.monto, pg.referencia
            FROM pagos pg
            INNER JOIN medios_pago mp ON mp.id = pg.medio_pago_id
            WHERE pg.venta_id = @venta_id;
            """;

        await using (var cmdPagos = new NpgsqlCommand(sqlPagos, conn))
        {
            cmdPagos.Parameters.AddWithValue("venta_id", id);
            await using var rPagos = await cmdPagos.ExecuteReaderAsync();
            while (await rPagos.ReadAsync())
            {
                pagos.Add(new VentaPagoDetalleDto(
                    rPagos.GetInt16(0),
                    rPagos.GetString(1),
                    rPagos.GetDecimal(2),
                    rPagos.IsDBNull(3) ? null : rPagos.GetString(3)
                ));
            }
        }

        return new VentaDetalleDto(
            ventaId, sucursalId, cajaId, usuarioId,
            subtotal, descuento, total, estado, estadoFiscal, creadoEn,
            items, pagos, motivoAnulacion, anuladaEn, anuladaPorUsuario, totalDevuelto,
            clienteId, clienteNombre
        );
    }

    public async Task<bool> AnularVentaAsync(
        long id, long usuarioId, string? motivo = null, long? cajaId = null, string? resolucionFiadoPagado = null, bool confirmarImpactoCajaAjena = false)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long sucursalId;
        long ventaCajaId;
        long? clienteId;
        const string sqlVenta = """
            SELECT sucursal_id, caja_id, cliente_id
            FROM ventas
            WHERE id = @id AND estado = 'COMPLETADA'
            FOR UPDATE;
            """;

        await using (var cmdVenta = new NpgsqlCommand(sqlVenta, conn, tx))
        {
            cmdVenta.Parameters.AddWithValue("id", id);
            await using var r = await cmdVenta.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                return false;

            sucursalId = r.GetInt64(0);
            ventaCajaId = r.GetInt64(1);
            clienteId = r.IsDBNull(2) ? null : r.GetInt64(2);
        }

        const string sqlCheckDev = "SELECT COUNT(*) FROM devoluciones WHERE venta_id = @venta_id;";
        await using (var cmdCheckDev = new NpgsqlCommand(sqlCheckDev, conn, tx))
        {
            cmdCheckDev.Parameters.AddWithValue("venta_id", id);
            var cantDev = Convert.ToInt64(await cmdCheckDev.ExecuteScalarAsync());
            if (cantDev > 0)
            {
                throw new InvalidOperationException(
                    "Esta venta ya tiene devoluciones parciales registradas. Devolvé los ítems restantes desde la pestaña Devoluciones.");
            }
        }

        // Verificar si la caja original donde se cobró la venta ya fue cerrada (y quién es su dueño)
        bool cajaOrigenCerrada;
        long cajaOrigenUsuarioId = usuarioId;
        string cajaOrigenUsername = "otro cajero";
        const string sqlCajaOrigen = """
            SELECT c.estado, c.usuario_id, COALESCE(u.username, 'otro cajero')
            FROM cajas c
            LEFT JOIN usuarios u ON u.id = c.usuario_id
            WHERE c.id = @cid
            FOR SHARE OF c;
            """;
        await using (var cmdCajaOrigen = new NpgsqlCommand(sqlCajaOrigen, conn, tx))
        {
            cmdCajaOrigen.Parameters.AddWithValue("cid", ventaCajaId);
            await using var rOrig = await cmdCajaOrigen.ExecuteReaderAsync();
            if (await rOrig.ReadAsync())
            {
                var estadoOrigen = rOrig.GetString(0);
                cajaOrigenCerrada = !string.Equals(estadoOrigen, "ABIERTA", StringComparison.OrdinalIgnoreCase);
                cajaOrigenUsuarioId = rOrig.GetInt64(1);
                cajaOrigenUsername = rOrig.GetString(2);
            }
            else
            {
                cajaOrigenCerrada = true;
            }
        }

        decimal montoEfectivoVenta;
        const string sqlEfectivo = """
            SELECT COALESCE(SUM(p.monto), 0)
            FROM pagos p
            INNER JOIN medios_pago mp ON mp.id = p.medio_pago_id
            WHERE p.venta_id = @venta_id
              AND UPPER(mp.nombre) = 'EFECTIVO';
            """;
        await using (var cmdEfec = new NpgsqlCommand(sqlEfectivo, conn, tx))
        {
            cmdEfec.Parameters.AddWithValue("venta_id", id);
            montoEfectivoVenta = Convert.ToDecimal(await cmdEfec.ExecuteScalarAsync());
        }

        // Hallazgo 7: Si la caja de origen está ABIERTA y pertenece a OTRO cajero, descontar efectivo de su arqueo exige confirmación explícita
        if (!cajaOrigenCerrada && cajaOrigenUsuarioId != usuarioId && montoEfectivoVenta > 0m && !confirmarImpactoCajaAjena)
        {
            throw new InvalidOperationException(
                $"CONFIRMACION_CAJA_AJENA: Esta venta tiene ${montoEfectivoVenta:N2} en efectivo en la caja abierta #{ventaCajaId} de '{cajaOrigenUsername}'. Anularla descontará ese efectivo de su arqueo actual. Confirmá explícitamente el impacto en caja ajena para continuar.");
        }

        long? cajaAnulacionId = null;
        if (cajaOrigenCerrada)
        {
            if (cajaId.HasValue && cajaId.Value > 0)
            {
                const string sqlCajaActual = "SELECT estado, sucursal_id, usuario_id FROM cajas WHERE id = @cid FOR SHARE;";
                await using var cmdCajaAct = new NpgsqlCommand(sqlCajaActual, conn, tx);
                cmdCajaAct.Parameters.AddWithValue("cid", cajaId.Value);
                await using var rAct = await cmdCajaAct.ExecuteReaderAsync();
                if (!await rAct.ReadAsync())
                    throw new InvalidOperationException("La caja indicada para registrar la anulación no existe.");

                var estAct = rAct.GetString(0);
                var sucAct = rAct.GetInt64(1);
                var usrAct = rAct.GetInt64(2);
                if (!string.Equals(estAct, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("La caja indicada para registrar la anulación no está abierta.");
                if (sucAct != sucursalId)
                    throw new InvalidOperationException("La caja indicada no pertenece a la sucursal de la venta.");
                if (usrAct != usuarioId)
                    throw new UnauthorizedAccessException($"No podés registrar el egreso de la anulación en la caja #{cajaId.Value} porque pertenece a otro usuario.");

                cajaAnulacionId = cajaId.Value;
            }
            else if (montoEfectivoVenta > 0m)
            {
                const string sqlCajaUsuario = """
                    SELECT id
                    FROM cajas
                    WHERE usuario_id = @uid AND sucursal_id = @suc AND estado = 'ABIERTA'
                    ORDER BY id DESC
                    LIMIT 1
                    FOR SHARE;
                    """;
                await using var cmdCajaUsr = new NpgsqlCommand(sqlCajaUsuario, conn, tx);
                cmdCajaUsr.Parameters.AddWithValue("uid", usuarioId);
                cmdCajaUsr.Parameters.AddWithValue("suc", sucursalId);
                var found = await cmdCajaUsr.ExecuteScalarAsync();
                if (found is null || found == DBNull.Value)
                {
                    throw new InvalidOperationException(
                        $"La caja #{ventaCajaId} donde se cobró la venta ya está cerrada. Abrí tu caja actual para anular la venta y registrar el egreso de efectivo (${montoEfectivoVenta:N2}).");
                }

                cajaAnulacionId = Convert.ToInt64(found);
            }
        }

        var items = new List<(long ProductoId, decimal Cantidad)>();
        const string sqlItems = """
            SELECT producto_id, cantidad
            FROM venta_detalles
            WHERE venta_id = @venta_id
            ORDER BY producto_id ASC;
            """;

        await using (var cmdItems = new NpgsqlCommand(sqlItems, conn, tx))
        {
            cmdItems.Parameters.AddWithValue("venta_id", id);
            await using var reader = await cmdItems.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                items.Add((reader.GetInt64(0), reader.GetDecimal(1)));
        }

        const string sqlMovimiento = """
            INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
            VALUES (@sucursal_id, @producto_id, @usuario_id, 'DEVOLUCION', @cantidad, @referencia_id, @motivo);
            """;

        const string sqlStock = """
            INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
            VALUES (@sucursal_id, @producto_id, @cantidad, now())
            ON CONFLICT (sucursal_id, producto_id)
            DO UPDATE SET cantidad = stock.cantidad + @cantidad,
                          actualizado_en = now();
            """;

        var motivoLimpio = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        if (motivoLimpio is not null && motivoLimpio.Length > 250)
            motivoLimpio = motivoLimpio[..250];

        var motivoMov = motivoLimpio is null ? $"Anulación venta #{id}" : $"Anulación venta #{id}: {motivoLimpio}";
        if (motivoMov.Length > 200)
            motivoMov = motivoMov[..200];

        foreach (var (productoId, cantidad) in items)
        {
            await using var cmdMov = new NpgsqlCommand(sqlMovimiento, conn, tx);
            cmdMov.Parameters.AddWithValue("sucursal_id", sucursalId);
            cmdMov.Parameters.AddWithValue("producto_id", productoId);
            cmdMov.Parameters.AddWithValue("usuario_id", usuarioId);
            cmdMov.Parameters.AddWithValue("cantidad", cantidad);
            cmdMov.Parameters.AddWithValue("referencia_id", id);
            cmdMov.Parameters.AddWithValue("motivo", motivoMov);
            await cmdMov.ExecuteNonQueryAsync();

            await using var cmdStock = new NpgsqlCommand(sqlStock, conn, tx);
            cmdStock.Parameters.AddWithValue("sucursal_id", sucursalId);
            cmdStock.Parameters.AddWithValue("producto_id", productoId);
            cmdStock.Parameters.AddWithValue("cantidad", cantidad);
            await cmdStock.ExecuteNonQueryAsync();

            await ReponerLoteActivoAsync(conn, tx, productoId, cantidad);
        }

        // Si tuvo pago en Cuenta Corriente, aplicar la política configurada para fiados pagados en parte
        if (clienteId.HasValue)
        {
            const string sqlFiado = """
                SELECT COALESCE(SUM(monto), 0)
                FROM pagos
                WHERE venta_id = @venta_id AND medio_pago_id = @mp;
                """;
            decimal montoFiado;
            await using (var cmdFiado = new NpgsqlCommand(sqlFiado, conn, tx))
            {
                cmdFiado.Parameters.AddWithValue("venta_id", id);
                cmdFiado.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
                montoFiado = Convert.ToDecimal(await cmdFiado.ExecuteScalarAsync());
            }

            if (montoFiado > 0m)
            {
                string politica = PoliticasAnulacionFiado.Elegible;
                await using (var cmdPol = new NpgsqlCommand(
                    "SELECT politica_anulacion_fiado_pagado FROM public.configuracion_operativa WHERE id = 1;", conn, tx))
                {
                    var objPol = await cmdPol.ExecuteScalarAsync() as string;
                    politica = PoliticasAnulacionFiado.Normalizar(objPol) ?? PoliticasAnulacionFiado.Elegible;
                }

                const string sqlCli = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
                decimal saldoAnterior;
                await using (var cmdCli = new NpgsqlCommand(sqlCli, conn, tx))
                {
                    cmdCli.Parameters.AddWithValue("id", clienteId.Value);
                    saldoAnterior = Convert.ToDecimal(await cmdCli.ExecuteScalarAsync());
                }

                var deudaCubierta = Math.Max(0m, saldoAnterior);
                var montoRevDeuda = Math.Min(montoFiado, deudaCubierta);
                var excedentePagado = Math.Round(montoFiado - montoRevDeuda, 2, MidpointRounding.AwayFromZero);

                if (excedentePagado <= 0m)
                {
                    // Toda la venta fiada seguía impaga: revertir directamente la deuda
                    var saldoPosterior = saldoAnterior - montoFiado;
                    await ActualizarSaldoYRegistrarReversionAsync(
                        conn, tx, clienteId.Value, id, usuarioId, montoFiado, saldoAnterior, saldoPosterior, motivoMov);
                }
                else
                {
                    string accionExcedente;
                    if (politica == PoliticasAnulacionFiado.SoloDevoluciones)
                    {
                        throw new InvalidOperationException(
                            $"Esta venta fiada ya tiene ${excedentePagado:N2} abonados. Según la política configurada (SOLO_DEVOLUCIONES), registrá la devolución desde la pestaña Devoluciones para elegir cómo reintegrar el excedente.");
                    }
                    else if (politica == PoliticasAnulacionFiado.SaldoAFavor)
                    {
                        accionExcedente = PoliticasAnulacionFiado.SaldoAFavor;
                    }
                    else if (politica == PoliticasAnulacionFiado.DevolverEfectivo)
                    {
                        accionExcedente = PoliticasAnulacionFiado.DevolverEfectivo;
                    }
                    else
                    {
                        var resNorm = (resolucionFiadoPagado ?? string.Empty).Trim().ToUpperInvariant();
                        if (resNorm != PoliticasAnulacionFiado.SaldoAFavor && resNorm != PoliticasAnulacionFiado.DevolverEfectivo)
                        {
                            throw new InvalidOperationException(
                                $"Esta venta fiada ya tiene ${excedentePagado:N2} abonados. Indicá cómo resolver lo ya pagado: SALDO_A_FAVOR o DEVOLVER_EFECTIVO.");
                        }
                        accionExcedente = resNorm;
                    }

                    if (accionExcedente == PoliticasAnulacionFiado.SaldoAFavor)
                    {
                        // Acreditar el total fiado: la parte ya pagada queda como saldo a favor (saldo_actual negativo)
                        var saldoPosterior = saldoAnterior - montoFiado;
                        var descAfavor = $"{motivoMov} (saldo a favor: ${excedentePagado:N2})";
                        if (descAfavor.Length > 250) descAfavor = descAfavor[..250];
                        await ActualizarSaldoYRegistrarReversionAsync(
                            conn, tx, clienteId.Value, id, usuarioId, montoFiado, saldoAnterior, saldoPosterior, descAfavor);
                    }
                    else
                    {
                        // Cancelar la deuda restante y devolver el excedente ya pagado como egreso en la caja abierta del usuario
                        var cajaDevolucionId = await ResolverYValidarCajaAbiertaPropiaAsync(
                            conn, tx, cajaId ?? cajaAnulacionId, usuarioId, sucursalId,
                            $"Para devolver en efectivo los ${excedentePagado:N2} ya pagados de esta venta fiada debés tener una caja abierta.");
                        cajaAnulacionId ??= cajaDevolucionId;

                        if (montoRevDeuda > 0m)
                        {
                            var saldoPosterior = saldoAnterior - montoRevDeuda;
                            await ActualizarSaldoYRegistrarReversionAsync(
                                conn, tx, clienteId.Value, id, usuarioId, montoRevDeuda, saldoAnterior, saldoPosterior, motivoMov);
                        }

                        var descEgrFiado = motivoLimpio is null
                            ? $"Reintegro por anulación fiado pagado Venta #{id}"
                            : $"Reintegro por anulación fiado pagado Venta #{id}: {motivoLimpio}";
                        if (descEgrFiado.Length > 250) descEgrFiado = descEgrFiado[..250];

                        const string sqlEgrFiado = """
                            INSERT INTO movimientos_caja (caja_id, usuario_id, tipo, categoria, monto, descripcion)
                            VALUES (@caja_id, @usuario_id, 'EGRESO', 'ANULACION', @monto, @descripcion);
                            """;
                        await using var cmdEgrFiado = new NpgsqlCommand(sqlEgrFiado, conn, tx);
                        cmdEgrFiado.Parameters.AddWithValue("caja_id", cajaDevolucionId);
                        cmdEgrFiado.Parameters.AddWithValue("usuario_id", usuarioId);
                        cmdEgrFiado.Parameters.AddWithValue("monto", excedentePagado);
                        cmdEgrFiado.Parameters.AddWithValue("descripcion", descEgrFiado);
                        await cmdEgrFiado.ExecuteNonQueryAsync();
                    }
                }
            }
        }

        if (cajaOrigenCerrada && montoEfectivoVenta > 0m && cajaAnulacionId.HasValue)
        {
            var descEgreso = motivoLimpio is null
                ? $"Egreso por anulación Venta #{id} (caja cerrada #{ventaCajaId})"
                : $"Egreso por anulación Venta #{id} (caja cerrada #{ventaCajaId}): {motivoLimpio}";
            if (descEgreso.Length > 250)
                descEgreso = descEgreso[..250];

            const string sqlEgreso = """
                INSERT INTO movimientos_caja (caja_id, usuario_id, tipo, categoria, monto, descripcion)
                VALUES (@caja_id, @usuario_id, 'EGRESO', 'ANULACION', @monto, @descripcion);
                """;
            await using var cmdEgr = new NpgsqlCommand(sqlEgreso, conn, tx);
            cmdEgr.Parameters.AddWithValue("caja_id", cajaAnulacionId.Value);
            cmdEgr.Parameters.AddWithValue("usuario_id", usuarioId);
            cmdEgr.Parameters.AddWithValue("monto", montoEfectivoVenta);
            cmdEgr.Parameters.AddWithValue("descripcion", descEgreso);
            await cmdEgr.ExecuteNonQueryAsync();
        }

        // Hallazgo 7: Registrar contracargos/reversas pendientes para todos los pagos electrónicos (Débito, Crédito, QR, Transferencia, etc.)
        var pagosElectronicos = new List<(short MedioPagoId, decimal Monto, string? Referencia)>();
        const string sqlPagosElec = """
            SELECT p.medio_pago_id, p.monto, p.referencia
            FROM pagos p
            INNER JOIN medios_pago mp ON mp.id = p.medio_pago_id
            WHERE p.venta_id = @venta_id
              AND p.medio_pago_id <> @mp_cc
              AND UPPER(mp.nombre) <> 'EFECTIVO'
              AND p.monto > 0;
            """;
        await using (var cmdElec = new NpgsqlCommand(sqlPagosElec, conn, tx))
        {
            cmdElec.Parameters.AddWithValue("venta_id", id);
            cmdElec.Parameters.AddWithValue("mp_cc", MedioPagoCuentaCorriente);
            await using var rElec = await cmdElec.ExecuteReaderAsync();
            while (await rElec.ReadAsync())
                pagosElectronicos.Add((rElec.GetInt16(0), rElec.GetDecimal(1), rElec.IsDBNull(2) ? null : rElec.GetString(2)));
        }

        foreach (var pe in pagosElectronicos)
        {
            const string sqlInsContra = """
                INSERT INTO public.contracargos_pendientes
                    (venta_id, devolucion_id, medio_pago_id, monto, referencia_original, estado, observaciones, creado_por)
                VALUES
                    (@venta_id, NULL, @mp, @monto, @ref_orig, 'PENDIENTE', @obs, @uid);
                """;
            await using var cmdContra = new NpgsqlCommand(sqlInsContra, conn, tx);
            cmdContra.Parameters.AddWithValue("venta_id", id);
            cmdContra.Parameters.AddWithValue("mp", pe.MedioPagoId);
            cmdContra.Parameters.AddWithValue("monto", pe.Monto);
            cmdContra.Parameters.Add(new NpgsqlParameter("ref_orig", NpgsqlDbType.Varchar) { Value = (object?)pe.Referencia ?? DBNull.Value });
            cmdContra.Parameters.Add(new NpgsqlParameter("obs", NpgsqlDbType.Varchar) { Value = (object?)motivoMov ?? DBNull.Value });
            cmdContra.Parameters.AddWithValue("uid", usuarioId);
            await cmdContra.ExecuteNonQueryAsync();
        }

        const string sqlAnular = """
            UPDATE ventas
            SET estado = 'ANULADA',
                anulada_por = @usuario_id,
                anulada_en = now(),
                motivo_anulacion = @motivo,
                caja_anulacion_id = @caja_anulacion_id,
                anulada_post_cierre = @anulada_post_cierre
            WHERE id = @id;
            """;

        await using var cmdAnular = new NpgsqlCommand(sqlAnular, conn, tx);
        cmdAnular.Parameters.AddWithValue("id", id);
        cmdAnular.Parameters.AddWithValue("usuario_id", usuarioId);
        cmdAnular.Parameters.Add(new NpgsqlParameter("motivo", NpgsqlDbType.Varchar)
        {
            Value = (object?)motivoLimpio ?? DBNull.Value
        });
        cmdAnular.Parameters.Add(new NpgsqlParameter("caja_anulacion_id", NpgsqlDbType.Bigint)
        {
            Value = (object?)cajaAnulacionId ?? DBNull.Value
        });
        cmdAnular.Parameters.AddWithValue("anulada_post_cierre", cajaOrigenCerrada);
        await cmdAnular.ExecuteNonQueryAsync();

        await tx.CommitAsync();
        return true;
    }

    public async Task<RegistrarDevolucionResultadoDto> RegistrarDevolucionAsync(RegistrarDevolucionDto dto)
    {
        var motivo = (dto.Motivo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(motivo))
            throw new InvalidOperationException("El motivo de la devolución es obligatorio.");
        if (motivo.Length > 250)
            motivo = motivo[..250];

        if (dto.Items.Count == 0 || dto.Items.Any(i => i.Cantidad <= 0))
            throw new InvalidOperationException("Indicá al menos un producto con cantidad mayor a cero.");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        const string sqlVenta = """
            SELECT sucursal_id, subtotal, total, estado, cliente_id
            FROM ventas
            WHERE id = @id
            FOR UPDATE;
            """;

        long sucursalId;
        decimal ventaSubtotal, ventaTotal;
        string estado;
        long? clienteId;

        await using (var cmdVenta = new NpgsqlCommand(sqlVenta, conn, tx))
        {
            cmdVenta.Parameters.AddWithValue("id", dto.VentaId);
            await using var r = await cmdVenta.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                throw new InvalidOperationException($"No existe la venta #{dto.VentaId}.");

            sucursalId = r.GetInt64(0);
            ventaSubtotal = r.GetDecimal(1);
            ventaTotal = r.GetDecimal(2);
            estado = r.GetString(3);
            clienteId = r.IsDBNull(4) ? null : r.GetInt64(4);
        }

        if (estado != "COMPLETADA")
            throw new InvalidOperationException("Solo se pueden registrar devoluciones sobre ventas en estado COMPLETADA.");

        string nombreMedioSolicitado;
        const string sqlMedio = "SELECT UPPER(nombre) FROM medios_pago WHERE id = @mp;";
        await using (var cmdMedio = new NpgsqlCommand(sqlMedio, conn, tx))
        {
            cmdMedio.Parameters.AddWithValue("mp", dto.MedioPagoId);
            var objMp = await cmdMedio.ExecuteScalarAsync() as string;
            if (string.IsNullOrWhiteSpace(objMp))
                throw new InvalidOperationException($"El medio de pago #{dto.MedioPagoId} no existe.");
            nombreMedioSolicitado = objMp;
        }
        var esEfectivoSolicitado = string.Equals(nombreMedioSolicitado, "EFECTIVO", StringComparison.OrdinalIgnoreCase);

        var vendidos = new Dictionary<long, (decimal Cantidad, decimal SubtotalNeto)>();
        const string sqlVendidos = """
            SELECT producto_id, SUM(cantidad), SUM(subtotal)
            FROM venta_detalles
            WHERE venta_id = @venta_id
            GROUP BY producto_id;
            """;

        await using (var cmdVendidos = new NpgsqlCommand(sqlVendidos, conn, tx))
        {
            cmdVendidos.Parameters.AddWithValue("venta_id", dto.VentaId);
            await using var r = await cmdVendidos.ExecuteReaderAsync();
            while (await r.ReadAsync())
                vendidos[r.GetInt64(0)] = (r.GetDecimal(1), r.GetDecimal(2));
        }

        var yaDevueltos = new Dictionary<long, decimal>();
        const string sqlDevueltos = """
            SELECT dd.producto_id, SUM(dd.cantidad)
            FROM devolucion_detalles dd
            INNER JOIN devoluciones d ON d.id = dd.devolucion_id
            WHERE d.venta_id = @venta_id
            GROUP BY dd.producto_id;
            """;

        await using (var cmdDevueltos = new NpgsqlCommand(sqlDevueltos, conn, tx))
        {
            cmdDevueltos.Parameters.AddWithValue("venta_id", dto.VentaId);
            await using var r = await cmdDevueltos.ExecuteReaderAsync();
            while (await r.ReadAsync())
                yaDevueltos[r.GetInt64(0)] = r.GetDecimal(1);
        }

        decimal yaReintegradoTotal;
        const string sqlReintegrado = "SELECT COALESCE(SUM(total_reintegrado), 0) FROM devoluciones WHERE venta_id = @venta_id;";
        await using (var cmdReint = new NpgsqlCommand(sqlReintegrado, conn, tx))
        {
            cmdReint.Parameters.AddWithValue("venta_id", dto.VentaId);
            yaReintegradoTotal = Convert.ToDecimal(await cmdReint.ExecuteScalarAsync());
        }

        var factorNeto = ventaSubtotal > 0m ? (ventaTotal / ventaSubtotal) : 1m;
        var restanteReintegrable = Math.Max(0m, ventaTotal - yaReintegradoTotal);

        var lineas = new List<(long ProductoId, decimal Cantidad, decimal PrecioUnitario, decimal Monto)>();
        decimal totalDevolucion = 0m;

        foreach (var grupo in dto.Items.GroupBy(i => i.ProductoId).OrderBy(g => g.Key))
        {
            var productoId = grupo.Key;
            var cantSolicitada = grupo.Sum(x => x.Cantidad);

            if (!vendidos.TryGetValue(productoId, out var vend))
                throw new InvalidOperationException($"El producto #{productoId} no pertenece a la venta #{dto.VentaId}.");

            var prevDev = yaDevueltos.GetValueOrDefault(productoId, 0m);
            var disponible = vend.Cantidad - prevDev;

            if (cantSolicitada > disponible)
            {
                throw new InvalidOperationException(
                    $"Cantidad a devolver ({cantSolicitada:0.###}) supera lo disponible ({disponible:0.###}) para el producto #{productoId}.");
            }

            var precioUnitEfectivo = vend.Cantidad > 0m ? (vend.SubtotalNeto / vend.Cantidad) * factorNeto : 0m;
            var montoLinea = Math.Round(precioUnitEfectivo * cantSolicitada, 2, MidpointRounding.AwayFromZero);
            if (totalDevolucion + montoLinea > restanteReintegrable)
                montoLinea = Math.Max(0m, restanteReintegrable - totalDevolucion);

            totalDevolucion += montoLinea;
            lineas.Add((productoId, cantSolicitada, Math.Round(precioUnitEfectivo, 2, MidpointRounding.AwayFromZero), montoLinea));
        }

        // Falla 2: Si la venta tuvo monto fiado con deuda pendiente, el reintegro primero reduce esa deuda.
        // Solo se puede devolver plata (efectivo u otro medio) por la parte efectivamente pagada.
        decimal montoFiadoVenta;
        const string sqlFiadoVenta = """
            SELECT COALESCE(SUM(monto), 0)
            FROM pagos
            WHERE venta_id = @venta_id AND medio_pago_id = @mp;
            """;
        await using (var cmdFiadoVenta = new NpgsqlCommand(sqlFiadoVenta, conn, tx))
        {
            cmdFiadoVenta.Parameters.AddWithValue("venta_id", dto.VentaId);
            cmdFiadoVenta.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
            montoFiadoVenta = Convert.ToDecimal(await cmdFiadoVenta.ExecuteScalarAsync());
        }

        decimal reversionesPreviasVenta = 0m;
        if (montoFiadoVenta > 0m)
        {
            const string sqlRevPrev = """
                SELECT COALESCE(SUM(monto), 0)
                FROM movimientos_cuenta_corriente
                WHERE venta_id = @venta_id AND tipo = 'REVERSION';
                """;
            await using var cmdRevPrev = new NpgsqlCommand(sqlRevPrev, conn, tx);
            cmdRevPrev.Parameters.AddWithValue("venta_id", dto.VentaId);
            reversionesPreviasVenta = Convert.ToDecimal(await cmdRevPrev.ExecuteScalarAsync());
        }

        var deudaVentaTeorica = Math.Max(0m, montoFiadoVenta - reversionesPreviasVenta);
        decimal deudaPendienteVenta = 0m;
        decimal montoDescontadoCc = 0m;
        decimal saldoAnteriorCli = 0m;

        if (dto.MedioPagoId == MedioPagoCuentaCorriente && !clienteId.HasValue)
            throw new InvalidOperationException("Solo podés reintegrar a Cuenta Corriente una venta asociada a un cliente.");

        if (clienteId.HasValue && totalDevolucion > 0m && (deudaVentaTeorica > 0m || dto.MedioPagoId == MedioPagoCuentaCorriente))
        {
            const string sqlCli = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
            await using (var cmdCli = new NpgsqlCommand(sqlCli, conn, tx))
            {
                cmdCli.Parameters.AddWithValue("id", clienteId.Value);
                saldoAnteriorCli = Convert.ToDecimal(await cmdCli.ExecuteScalarAsync());
            }

            deudaPendienteVenta = Math.Min(deudaVentaTeorica, Math.Max(0m, saldoAnteriorCli));

            if (dto.MedioPagoId == MedioPagoCuentaCorriente)
            {
                if (montoFiadoVenta > 0m)
                {
                    if (totalDevolucion > deudaPendienteVenta)
                    {
                        throw new InvalidOperationException(
                            $"La deuda pendiente de esta venta (${deudaPendienteVenta:N2}) es menor al reintegro (${totalDevolucion:N2}). Elegí EFECTIVO u otro medio para devolver la parte ya pagada (${totalDevolucion - deudaPendienteVenta:N2}).");
                    }
                    montoDescontadoCc = totalDevolucion;
                }
                else
                {
                    if (saldoAnteriorCli < totalDevolucion)
                    {
                        throw new InvalidOperationException(
                            $"El saldo pendiente del cliente (${saldoAnteriorCli:N2}) es menor al reintegro (${totalDevolucion:N2}). Elegí EFECTIVO u otro medio para devolver la diferencia.");
                    }
                    montoDescontadoCc = totalDevolucion;
                }
            }
            else if (deudaPendienteVenta > 0m)
            {
                montoDescontadoCc = Math.Min(totalDevolucion, deudaPendienteVenta);
            }
        }

        var montoReintegradoMedio = Math.Round(totalDevolucion - montoDescontadoCc, 2, MidpointRounding.AwayFromZero);
        var medioPagoPersistido = (montoReintegradoMedio == 0m && montoDescontadoCc > 0m)
            ? MedioPagoCuentaCorriente
            : dto.MedioPagoId;

        // Hallazgo 6: En devoluciones sobre pagos combinados, limitar el reintegro en EFECTIVO al efectivo neto realmente cobrado en la venta
        if (esEfectivoSolicitado && montoReintegradoMedio > 0m)
        {
            decimal montoEfectivoCobrado;
            const string sqlEfecVenta = """
                SELECT COALESCE(SUM(p.monto), 0)
                FROM pagos p
                INNER JOIN medios_pago mp ON mp.id = p.medio_pago_id
                WHERE p.venta_id = @venta_id
                  AND UPPER(mp.nombre) = 'EFECTIVO';
                """;
            await using (var cmdEfV = new NpgsqlCommand(sqlEfecVenta, conn, tx))
            {
                cmdEfV.Parameters.AddWithValue("venta_id", dto.VentaId);
                montoEfectivoCobrado = Convert.ToDecimal(await cmdEfV.ExecuteScalarAsync());
            }

            decimal efectivoYaDevuelto;
            const string sqlEfecDev = """
                SELECT COALESCE(SUM(GREATEST(d.total_reintegrado - d.monto_descontado_cc, 0)), 0)
                FROM devoluciones d
                INNER JOIN medios_pago mp ON mp.id = d.medio_pago_id
                WHERE d.venta_id = @venta_id
                  AND UPPER(mp.nombre) = 'EFECTIVO';
                """;
            await using (var cmdEfD = new NpgsqlCommand(sqlEfecDev, conn, tx))
            {
                cmdEfD.Parameters.AddWithValue("venta_id", dto.VentaId);
                efectivoYaDevuelto = Convert.ToDecimal(await cmdEfD.ExecuteScalarAsync());
            }

            var montoFiadoYaAbonado = Math.Max(0m, Math.Round(deudaVentaTeorica - deudaPendienteVenta, 2, MidpointRounding.AwayFromZero));
            var efectivoDisponible = Math.Max(0m, Math.Round(montoEfectivoCobrado + montoFiadoYaAbonado - efectivoYaDevuelto, 2, MidpointRounding.AwayFromZero));
            if (montoReintegradoMedio > efectivoDisponible)
            {
                throw new InvalidOperationException(
                    $"No podés reintegrar ${montoReintegradoMedio:N2} en Efectivo: esta venta solo tiene ${efectivoDisponible:N2} disponibles cobrados en efectivo/fiado abonado (el resto se cobró con medios electrónicos). Elegí el medio electrónico correspondiente o dividí la devolución.");
            }
        }

        // Hallazgo 6: Si el reintegro es por medio electrónico (Tarjeta/QR/Transferencia), exigir y registrar referencia de reversa electrónica
        var esMedioElectronico = !esEfectivoSolicitado && medioPagoPersistido != MedioPagoCuentaCorriente && montoReintegradoMedio > 0m;
        var referenciaReversaLimpia = string.IsNullOrWhiteSpace(dto.ReferenciaReversa) ? null : dto.ReferenciaReversa.Trim();
        if (referenciaReversaLimpia is not null && referenciaReversaLimpia.Length > 120)
            referenciaReversaLimpia = referenciaReversaLimpia[..120];

        if (esMedioElectronico && string.IsNullOrWhiteSpace(referenciaReversaLimpia))
        {
            throw new InvalidOperationException(
                $"Para reintegrar ${montoReintegradoMedio:N2} por {nombreMedioSolicitado} debés ingresar la referencia de reversa electrónica (número de cupón, lote u operación).");
        }

        // Falla 4: Exigir caja abierta y perteneciente al usuario que devuelve para reintegros en efectivo
        var requiereCajaEfectivo = esEfectivoSolicitado && montoReintegradoMedio > 0m;
        if (requiereCajaEfectivo && (!dto.CajaId.HasValue || dto.CajaId.Value <= 0))
        {
            throw new InvalidOperationException(
                "Para registrar un reintegro en efectivo debés tener una caja abierta.");
        }

        if (dto.CajaId.HasValue)
        {
            const string sqlCaja = "SELECT estado, sucursal_id, usuario_id FROM cajas WHERE id = @caja_id FOR SHARE;";
            await using var cmdCaja = new NpgsqlCommand(sqlCaja, conn, tx);
            cmdCaja.Parameters.AddWithValue("caja_id", dto.CajaId.Value);
            await using var rCaja = await cmdCaja.ExecuteReaderAsync();
            if (!await rCaja.ReadAsync())
                throw new InvalidOperationException("La caja indicada no existe.");
            var estadoCaja = rCaja.GetString(0);
            var cajaSucursalId = rCaja.GetInt64(1);
            var cajaUsuarioId = rCaja.GetInt64(2);
            if (!string.Equals(estadoCaja, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La caja indicada no está abierta.");
            if (cajaSucursalId != sucursalId)
                throw new InvalidOperationException("La caja indicada no pertenece a la sucursal de la venta.");
            if (cajaUsuarioId != dto.UsuarioId)
                throw new UnauthorizedAccessException(
                    $"No podés registrar devoluciones en la caja #{dto.CajaId.Value} porque pertenece a otro usuario.");
        }

        if (montoDescontadoCc > 0m && clienteId.HasValue)
        {
            var saldoPosterior = saldoAnteriorCli - montoDescontadoCc;
            const string sqlUpdCli = "UPDATE clientes SET saldo_actual = @s, actualizado_en = now() WHERE id = @id;";
            await using (var cmdUpd = new NpgsqlCommand(sqlUpdCli, conn, tx))
            {
                cmdUpd.Parameters.AddWithValue("s", saldoPosterior);
                cmdUpd.Parameters.AddWithValue("id", clienteId.Value);
                await cmdUpd.ExecuteNonQueryAsync();
            }

            var descCc = $"Devolución parcial Venta #{dto.VentaId}: {motivo}";
            if (descCc.Length > 250) descCc = descCc[..250];

            const string sqlMovCc = """
                INSERT INTO movimientos_cuenta_corriente
                    (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
                VALUES
                    (@cliente_id, @venta_id, @caja_id, @usuario_id, @mp, 'REVERSION', @monto, @sa, @sp, @desc);
                """;
            await using var cmdCc = new NpgsqlCommand(sqlMovCc, conn, tx);
            cmdCc.Parameters.AddWithValue("cliente_id", clienteId.Value);
            cmdCc.Parameters.AddWithValue("venta_id", dto.VentaId);
            cmdCc.Parameters.Add(new NpgsqlParameter("caja_id", NpgsqlDbType.Bigint) { Value = dto.CajaId.HasValue ? dto.CajaId.Value : DBNull.Value });
            cmdCc.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdCc.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
            cmdCc.Parameters.AddWithValue("monto", montoDescontadoCc);
            cmdCc.Parameters.AddWithValue("sa", saldoAnteriorCli);
            cmdCc.Parameters.AddWithValue("sp", saldoPosterior);
            cmdCc.Parameters.AddWithValue("desc", descCc);
            await cmdCc.ExecuteNonQueryAsync();

            await using var cmdUpdSaldoV = new NpgsqlCommand(
                "UPDATE ventas SET saldo_pendiente_cc = GREATEST(0, saldo_pendiente_cc - @m) WHERE id = @vid;", conn, tx);
            cmdUpdSaldoV.Parameters.AddWithValue("m", montoDescontadoCc);
            cmdUpdSaldoV.Parameters.AddWithValue("vid", dto.VentaId);
            await cmdUpdSaldoV.ExecuteNonQueryAsync();
        }

        const string sqlInsertDev = """
            INSERT INTO devoluciones (venta_id, sucursal_id, caja_id, usuario_id, medio_pago_id, total_reintegrado, monto_descontado_cc, motivo, referencia_reversa)
            VALUES (@venta_id, @sucursal_id, @caja_id, @usuario_id, @medio_pago_id, @total_reintegrado, @monto_descontado_cc, @motivo, @referencia_reversa)
            RETURNING id;
            """;

        long devolucionId;
        await using (var cmdDev = new NpgsqlCommand(sqlInsertDev, conn, tx))
        {
            cmdDev.Parameters.AddWithValue("venta_id", dto.VentaId);
            cmdDev.Parameters.AddWithValue("sucursal_id", sucursalId);
            cmdDev.Parameters.Add(new NpgsqlParameter("caja_id", NpgsqlDbType.Bigint)
            {
                Value = dto.CajaId.HasValue ? dto.CajaId.Value : DBNull.Value
            });
            cmdDev.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdDev.Parameters.AddWithValue("medio_pago_id", medioPagoPersistido);
            cmdDev.Parameters.AddWithValue("total_reintegrado", totalDevolucion);
            cmdDev.Parameters.AddWithValue("monto_descontado_cc", montoDescontadoCc);
            cmdDev.Parameters.AddWithValue("motivo", motivo);
            cmdDev.Parameters.Add(new NpgsqlParameter("referencia_reversa", NpgsqlDbType.Varchar)
            {
                Value = (object?)referenciaReversaLimpia ?? DBNull.Value
            });
            devolucionId = Convert.ToInt64(await cmdDev.ExecuteScalarAsync());
        }

        const string sqlInsertDet = """
            INSERT INTO devolucion_detalles (devolucion_id, producto_id, cantidad, precio_unitario, monto_reintegrado)
            VALUES (@devolucion_id, @producto_id, @cantidad, @precio_unitario, @monto_reintegrado);
            """;

        const string sqlMov = """
            INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
            VALUES (@sucursal_id, @producto_id, @usuario_id, 'DEVOLUCION', @cantidad, @referencia_id, @motivo);
            """;

        const string sqlStock = """
            INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
            VALUES (@sucursal_id, @producto_id, @cantidad, now())
            ON CONFLICT (sucursal_id, producto_id)
            DO UPDATE SET cantidad = stock.cantidad + @cantidad,
                          actualizado_en = now();
            """;

        var motivoMov = $"Devolución #{devolucionId} (Venta #{dto.VentaId}): {motivo}";
        if (motivoMov.Length > 200)
            motivoMov = motivoMov[..200];

        foreach (var (productoId, cantidad, precioUnit, monto) in lineas)
        {
            await using var cmdDet = new NpgsqlCommand(sqlInsertDet, conn, tx);
            cmdDet.Parameters.AddWithValue("devolucion_id", devolucionId);
            cmdDet.Parameters.AddWithValue("producto_id", productoId);
            cmdDet.Parameters.AddWithValue("cantidad", cantidad);
            cmdDet.Parameters.AddWithValue("precio_unitario", precioUnit);
            cmdDet.Parameters.AddWithValue("monto_reintegrado", monto);
            await cmdDet.ExecuteNonQueryAsync();

            await using var cmdMov = new NpgsqlCommand(sqlMov, conn, tx);
            cmdMov.Parameters.AddWithValue("sucursal_id", sucursalId);
            cmdMov.Parameters.AddWithValue("producto_id", productoId);
            cmdMov.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdMov.Parameters.AddWithValue("cantidad", cantidad);
            cmdMov.Parameters.AddWithValue("referencia_id", devolucionId);
            cmdMov.Parameters.AddWithValue("motivo", motivoMov);
            await cmdMov.ExecuteNonQueryAsync();

            await using var cmdStock = new NpgsqlCommand(sqlStock, conn, tx);
            cmdStock.Parameters.AddWithValue("sucursal_id", sucursalId);
            cmdStock.Parameters.AddWithValue("producto_id", productoId);
            cmdStock.Parameters.AddWithValue("cantidad", cantidad);
            await cmdStock.ExecuteNonQueryAsync();

            await ReponerLoteActivoAsync(conn, tx, productoId, cantidad);
        }

        await tx.CommitAsync();
        return new RegistrarDevolucionResultadoDto(devolucionId, dto.VentaId, totalDevolucion, montoDescontadoCc, montoReintegradoMedio);
    }

    public async Task<List<DevolucionResumenDto>> ObtenerDevolucionesPorVentaAsync(long ventaId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var cabeceras = new List<(long Id, long VentaId, long? CajaId, string Usuario, string MedioPago, decimal Total, string Motivo, DateTimeOffset CreadoEn, string? ReferenciaReversa)>();
        const string sqlCab = """
            SELECT d.id, d.venta_id, d.caja_id, u.username, mp.nombre, d.total_reintegrado, d.motivo, d.creado_en, d.referencia_reversa
            FROM devoluciones d
            INNER JOIN usuarios u ON u.id = d.usuario_id
            INNER JOIN medios_pago mp ON mp.id = d.medio_pago_id
            WHERE d.venta_id = @venta_id
            ORDER BY d.creado_en DESC;
            """;

        await using (var cmd = new NpgsqlCommand(sqlCab, conn))
        {
            cmd.Parameters.AddWithValue("venta_id", ventaId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                cabeceras.Add((
                    r.GetInt64(0),
                    r.GetInt64(1),
                    r.IsDBNull(2) ? null : r.GetInt64(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetDecimal(5),
                    r.GetString(6),
                    r.GetFieldValue<DateTimeOffset>(7),
                    r.IsDBNull(8) ? null : r.GetString(8)
                ));
            }
        }

        var resultado = new List<DevolucionResumenDto>();
        const string sqlDet = """
            SELECT dd.producto_id, p.descripcion, dd.cantidad, dd.precio_unitario, dd.monto_reintegrado
            FROM devolucion_detalles dd
            INNER JOIN productos p ON p.id = dd.producto_id
            WHERE dd.devolucion_id = @dev_id
            ORDER BY dd.id;
            """;

        foreach (var cab in cabeceras)
        {
            var items = new List<DevolucionItemDetalleDto>();
            await using (var cmdDet = new NpgsqlCommand(sqlDet, conn))
            {
                cmdDet.Parameters.AddWithValue("dev_id", cab.Id);
                await using var rd = await cmdDet.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    items.Add(new DevolucionItemDetalleDto(
                        rd.GetInt64(0),
                        rd.GetString(1),
                        rd.GetDecimal(2),
                        rd.GetDecimal(3),
                        rd.GetDecimal(4)
                    ));
                }
            }

            resultado.Add(new DevolucionResumenDto(
                cab.Id, cab.VentaId, cab.CajaId, cab.Usuario, cab.MedioPago,
                cab.Total, cab.Motivo, cab.CreadoEn, items, cab.ReferenciaReversa
            ));
        }

        return resultado;
    }

    public async Task<List<ContracargoPendienteDto>> ObtenerContracargosAsync(string? estado = null, long? ventaId = null)
    {
        var lista = new List<ContracargoPendienteDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT c.id, c.venta_id, c.devolucion_id, c.medio_pago_id, mp.nombre,
                   c.monto, c.referencia_original, c.estado, c.referencia_reversa,
                   c.observaciones, uc.username, c.creado_en, ur.username, c.resuelto_en
            FROM public.contracargos_pendientes c
            INNER JOIN public.medios_pago mp ON mp.id = c.medio_pago_id
            INNER JOIN public.usuarios uc ON uc.id = c.creado_por
            LEFT JOIN public.usuarios ur ON ur.id = c.resuelto_por
            WHERE (@estado IS NULL OR c.estado = @estado)
              AND (@venta_id IS NULL OR c.venta_id = @venta_id)
            ORDER BY CASE WHEN c.estado = 'PENDIENTE' THEN 0 ELSE 1 END, c.creado_en DESC
            LIMIT 100;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("estado", NpgsqlDbType.Varchar)
        {
            Value = string.IsNullOrWhiteSpace(estado) ? DBNull.Value : estado.Trim().ToUpperInvariant()
        });
        cmd.Parameters.Add(new NpgsqlParameter("venta_id", NpgsqlDbType.Bigint)
        {
            Value = ventaId.HasValue ? ventaId.Value : DBNull.Value
        });

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new ContracargoPendienteDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.IsDBNull(2) ? null : r.GetInt64(2),
                r.GetInt16(3),
                r.GetString(4),
                r.GetDecimal(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.GetString(10),
                r.GetFieldValue<DateTimeOffset>(11),
                r.IsDBNull(12) ? null : r.GetString(12),
                r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13)
            ));
        }

        return lista;
    }

    public async Task<bool> ResolverContracargoAsync(long contracargoId, long usuarioId, string referenciaReversa, string? observaciones = null)
    {
        var refLimpia = (referenciaReversa ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(refLimpia))
            throw new InvalidOperationException("Ingresá la referencia de reversa electrónica (cupón/lote/operación) para marcar el contracargo como resuelto.");
        if (refLimpia.Length > 120)
            refLimpia = refLimpia[..120];

        var obsLimpia = string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim();
        if (obsLimpia is not null && obsLimpia.Length > 250)
            obsLimpia = obsLimpia[..250];

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            UPDATE public.contracargos_pendientes
            SET estado = 'RESUELTO',
                referencia_reversa = @ref,
                observaciones = COALESCE(@obs, observaciones),
                resuelto_por = @uid,
                resuelto_en = now()
            WHERE id = @id
              AND estado = 'PENDIENTE';
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", contracargoId);
        cmd.Parameters.AddWithValue("ref", refLimpia);
        cmd.Parameters.Add(new NpgsqlParameter("obs", NpgsqlDbType.Varchar) { Value = (object?)obsLimpia ?? DBNull.Value });
        cmd.Parameters.AddWithValue("uid", usuarioId);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<RegistrarVentaResultadoDto> RegistrarVentaAsync(RegistrarVentaDto dto, Func<bool>? autorizarDescuentoAlto = null)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var huellaIdempotencia = CalcularHuellaIdempotencia(dto);

        // 0. Idempotencia: si este UUID ya fue procesado, verificar que el contenido coincida antes de devolver la venta existente
        const string sqlIdem = "SELECT id, subtotal, total, COALESCE(vuelto, 0), idempotency_hash FROM ventas WHERE idempotency_key = @idempotency_key;";
        await using (var cmdIdem = new NpgsqlCommand(sqlIdem, conn, tx))
        {
            cmdIdem.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
            await using var rIdem = await cmdIdem.ExecuteReaderAsync();
            if (await rIdem.ReadAsync())
            {
                var existingId = rIdem.GetInt64(0);
                var existingSub = rIdem.GetDecimal(1);
                var existingTot = rIdem.GetDecimal(2);
                var existingVuelto = rIdem.GetDecimal(3);
                var existingHash = rIdem.IsDBNull(4) ? null : rIdem.GetString(4);
                await rIdem.CloseAsync();
                await tx.RollbackAsync();

                if (!string.IsNullOrWhiteSpace(existingHash) &&
                    !string.Equals(existingHash, huellaIdempotencia, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"La clave de idempotencia ya fue utilizada para la venta #{existingId} con un contenido distinto. Consultá el historial de ventas antes de volver a cobrar.");
                }

                return new RegistrarVentaResultadoDto(existingId, existingSub, existingTot, existingVuelto);
            }
        }

        // 0.1 Verificar que la caja exista, esté ABIERTA, sea de la sucursal y pertenezca al usuario que cobra
        const string sqlCheckCaja = """
            SELECT estado, usuario_id, sucursal_id
            FROM cajas
            WHERE id = @caja_id
            FOR SHARE;
            """;
        await using (var cmdCaja = new NpgsqlCommand(sqlCheckCaja, conn, tx))
        {
            cmdCaja.Parameters.AddWithValue("caja_id", dto.CajaId);
            await using var rCaja = await cmdCaja.ExecuteReaderAsync();
            if (!await rCaja.ReadAsync())
                throw new InvalidOperationException("La caja seleccionada no existe.");

            var estadoCaja = rCaja.GetString(0);
            var cajaUsuarioId = rCaja.GetInt64(1);
            var cajaSucursalId = rCaja.GetInt64(2);

            if (!string.Equals(estadoCaja, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La caja seleccionada no está abierta.");

            if (cajaSucursalId != dto.SucursalId)
                throw new InvalidOperationException($"La caja #{dto.CajaId} no pertenece a la sucursal #{dto.SucursalId}.");

            if (cajaUsuarioId != dto.UsuarioId)
                throw new UnauthorizedAccessException(
                    $"No podés registrar ventas en la caja #{dto.CajaId} porque fue abierta por otro cajero.");
        }

        // 0.2 Resolver lista de precios autoritativa desde la base de datos
        decimal ajusteListaPorcentaje = 0m;
        var preciosEspeciales = new Dictionary<long, decimal>();

        if (dto.ListaPrecioId.HasValue && dto.ListaPrecioId.Value > 0)
        {
            const string sqlLista = "SELECT ajuste_porcentaje FROM listas_precios WHERE id = @id AND activa = TRUE;";
            await using (var cmdLista = new NpgsqlCommand(sqlLista, conn, tx))
            {
                cmdLista.Parameters.AddWithValue("id", dto.ListaPrecioId.Value);
                var obj = await cmdLista.ExecuteScalarAsync();
                if (obj is null)
                    throw new InvalidOperationException("La lista de precios seleccionada no existe o está inactiva.");
                ajusteListaPorcentaje = Convert.ToDecimal(obj);
            }

            const string sqlEspeciales = "SELECT producto_id, precio_especial FROM lista_precio_items WHERE lista_id = @lista_id;";
            await using (var cmdEsp = new NpgsqlCommand(sqlEspeciales, conn, tx))
            {
                cmdEsp.Parameters.AddWithValue("lista_id", dto.ListaPrecioId.Value);
                await using var rEsp = await cmdEsp.ExecuteReaderAsync();
                while (await rEsp.ReadAsync())
                    preciosEspeciales[rEsp.GetInt64(0)] = rEsp.GetDecimal(1);
            }
        }

        // 0.3 Cargar precios, costos e IVA autoritativos desde productos (orden determinístico por ProductoId)
        var productoIdsOrdenados = dto.Items.Select(i => i.ProductoId).Distinct().OrderBy(id => id).ToArray();
        var catalogo = new Dictionary<long, (string Descripcion, decimal PrecioVenta, decimal CostoUnitario, decimal IvaPorcentaje, bool Activo)>();

        const string sqlProductos = """
            SELECT id, descripcion, precio_venta,
                   COALESCE(NULLIF(costo_actual, 0), precio_costo, 0),
                   COALESCE(iva_porcentaje, 21.00),
                   activo
            FROM productos
            WHERE id = ANY(@ids)
            ORDER BY id ASC;
            """;

        await using (var cmdProd = new NpgsqlCommand(sqlProductos, conn, tx))
        {
            cmdProd.Parameters.AddWithValue("ids", productoIdsOrdenados);
            await using var rProd = await cmdProd.ExecuteReaderAsync();
            while (await rProd.ReadAsync())
            {
                catalogo[rProd.GetInt64(0)] = (
                    rProd.GetString(1),
                    rProd.GetDecimal(2),
                    rProd.GetDecimal(3),
                    rProd.GetDecimal(4),
                    rProd.GetBoolean(5)
                );
            }
        }

        var itemsAutoritativos = new List<(long ProductoId, decimal Cantidad, decimal PrecioUnitario, decimal CostoUnitario, decimal IvaPorcentaje, decimal Descuento, decimal ImporteBruto, decimal Subtotal)>();
        foreach (var item in dto.Items)
        {
            if (!catalogo.TryGetValue(item.ProductoId, out var prod))
                throw new InvalidOperationException($"No existe el producto #{item.ProductoId}.");
            if (!prod.Activo)
                throw new InvalidOperationException($"El producto '{prod.Descripcion}' está inactivo y no se puede vender.");

            var precioUnit = preciosEspeciales.TryGetValue(item.ProductoId, out var especial)
                ? especial
                : ajusteListaPorcentaje == 0m
                    ? prod.PrecioVenta
                    : Math.Max(0m, Math.Round(prod.PrecioVenta * (1m + (ajusteListaPorcentaje / 100m)), 2, MidpointRounding.AwayFromZero));

            var importeBruto = Math.Round(item.Cantidad * precioUnit, 2, MidpointRounding.AwayFromZero);
            var descuentoItem = Math.Round(item.Descuento, 2, MidpointRounding.AwayFromZero);
            if (descuentoItem < 0m || descuentoItem > importeBruto)
                throw new InvalidOperationException($"Descuento inválido en '{prod.Descripcion}': debe estar entre $0 y ${importeBruto:N2}.");

            itemsAutoritativos.Add((
                item.ProductoId,
                item.Cantidad,
                precioUnit,
                prod.CostoUnitario,
                prod.IvaPorcentaje,
                descuentoItem,
                importeBruto,
                importeBruto - descuentoItem
            ));
        }

        var subtotal = itemsAutoritativos.Sum(i => i.Subtotal);
        var descuentoGeneral = Math.Round(dto.Descuento, 2, MidpointRounding.AwayFromZero);
        if (descuentoGeneral < 0m || descuentoGeneral > subtotal)
            throw new InvalidOperationException("El descuento general no puede ser negativo ni superar el subtotal.");

        var total = subtotal - descuentoGeneral;

        // Validar tope de descuento sobre precios autoritativos del servidor
        if (autorizarDescuentoAlto is not null)
        {
            const decimal topePct = 10m;
            var pctGeneral = subtotal > 0m ? (descuentoGeneral / subtotal) * 100m : 0m;
            var superaItem = itemsAutoritativos.Any(i => i.ImporteBruto > 0m && (i.Descuento / i.ImporteBruto) * 100m > topePct);
            if ((pctGeneral > topePct || superaItem) && !autorizarDescuentoAlto())
                throw new UnauthorizedAccessException("Descuento superior al 10% requiere autorización de supervisor.");
        }

        // 0.35 Validar pagos (los no-efectivo nunca pueden superar el total) y normalizar efectivo neto (sin vuelto) para el arqueo
        var mediosPagoNombres = new Dictionary<short, string>();
        const string sqlMedios = "SELECT id, UPPER(nombre) FROM medios_pago;";
        await using (var cmdMp = new NpgsqlCommand(sqlMedios, conn, tx))
        await using (var rMp = await cmdMp.ExecuteReaderAsync())
        {
            while (await rMp.ReadAsync())
                mediosPagoNombres[rMp.GetInt16(0)] = rMp.GetString(1);
        }

        var pagosNormalizados = new List<(short MedioPagoId, decimal Monto, string? Referencia, long? TarjetaId, bool EsEfectivo)>();
        foreach (var p in dto.Pagos)
        {
            if (!mediosPagoNombres.TryGetValue(p.MedioPagoId, out var nombreMp))
                throw new InvalidOperationException($"El medio de pago #{p.MedioPagoId} no existe.");

            var montoRedondeado = Math.Round(p.Monto, 2, MidpointRounding.AwayFromZero);
            if (montoRedondeado <= 0m)
                throw new InvalidOperationException("Todos los pagos deben tener un monto mayor a cero.");

            var esEfectivo = string.Equals(nombreMp, "EFECTIVO", StringComparison.OrdinalIgnoreCase);
            pagosNormalizados.Add((p.MedioPagoId, montoRedondeado, p.Referencia, p.TarjetaId, esEfectivo));
        }

        var totalNoEfectivo = pagosNormalizados.Where(p => !p.EsEfectivo).Sum(p => p.Monto);
        var totalEfectivoRecibido = pagosNormalizados.Where(p => p.EsEfectivo).Sum(p => p.Monto);
        var totalRecibido = totalNoEfectivo + totalEfectivoRecibido;

        if (totalNoEfectivo > total)
            throw new InvalidOperationException(
                $"Los pagos que no son en efectivo (${totalNoEfectivo:N2}) no pueden superar el total de la venta (${total:N2}).");

        if (totalEfectivoRecibido > 0m && totalNoEfectivo >= total)
            throw new InvalidOperationException(
                "El total de la venta ya está cubierto por medios que no son en efectivo; no corresponde agregar efectivo.");

        if (totalRecibido < total)
            throw new InvalidOperationException(
                $"El monto pagado (${totalRecibido:N2}) es menor al total autoritativo de la venta (${total:N2}).");

        var vuelto = Math.Round(totalRecibido - total, 2, MidpointRounding.AwayFromZero);

        // Descontar el vuelto del efectivo antes de persistir en pagos, de modo que SUM(pagos.monto) == total
        // y el arqueo refleje exactamente el efectivo neto que queda en caja.
        var pagosParaInsertar = new List<(short MedioPagoId, decimal Monto, string? Referencia, long? TarjetaId)>();
        var vueltoRestante = vuelto;
        for (int idx = 0; idx < pagosNormalizados.Count; idx++)
        {
            var p = pagosNormalizados[idx];
            if (!p.EsEfectivo)
            {
                pagosParaInsertar.Add((p.MedioPagoId, p.Monto, p.Referencia, p.TarjetaId));
                continue;
            }

            var descuentoVuelto = Math.Min(p.Monto, vueltoRestante);
            var montoNeto = Math.Round(p.Monto - descuentoVuelto, 2, MidpointRounding.AwayFromZero);
            vueltoRestante = Math.Round(vueltoRestante - descuentoVuelto, 2, MidpointRounding.AwayFromZero);
            if (montoNeto > 0m)
                pagosParaInsertar.Add((p.MedioPagoId, montoNeto, p.Referencia, p.TarjetaId));
        }

        // 0.4 Leer configuración operativa (venta sin stock) y validar/bloquear stock en orden ascendente de ProductoId
        bool permitirVentaSinStock = true;
        await using (var cmdCfg = new NpgsqlCommand("SELECT permitir_venta_sin_stock FROM public.configuracion_operativa WHERE id = 1;", conn, tx))
        {
            var objCfg = await cmdCfg.ExecuteScalarAsync();
            if (objCfg is bool b) permitirVentaSinStock = b;
        }

        const string sqlCheckStock = """
            SELECT cantidad
            FROM stock
            WHERE sucursal_id = @sucursal_id AND producto_id = @producto_id
            FOR UPDATE;
            """;

        var alertasStockNegativo = new List<string>();
        foreach (var grupo in itemsAutoritativos.GroupBy(i => i.ProductoId).OrderBy(g => g.Key))
        {
            var solicitado = grupo.Sum(i => i.Cantidad);
            await using var cmdCheck = new NpgsqlCommand(sqlCheckStock, conn, tx);
            cmdCheck.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
            cmdCheck.Parameters.AddWithValue("producto_id", grupo.Key);

            var stockObj = await cmdCheck.ExecuteScalarAsync();
            var disponible = stockObj is null ? 0m : Convert.ToDecimal(stockObj);

            if (disponible < solicitado)
            {
                if (!permitirVentaSinStock)
                {
                    throw new InvalidOperationException(
                        $"Stock insuficiente para producto #{grupo.Key}. Disponible: {disponible:0.###}, solicitado: {solicitado:0.###}.");
                }

                var descProd = catalogo[grupo.Key].Descripcion;
                alertasStockNegativo.Add($"{descProd} (#{grupo.Key}): {disponible:0.###} -> {(disponible - solicitado):0.###}");
            }
        }

        // 0.5 Validar cliente / límite de crédito si hay pago en Cuenta Corriente
        var montoFiado = dto.Pagos.Where(p => p.MedioPagoId == MedioPagoCuentaCorriente).Sum(p => p.Monto);
        if (montoFiado > total)
            throw new InvalidOperationException("El monto en Cuenta Corriente no puede superar el total de la venta.");
        decimal clienteSaldoAnterior = 0m;

        if (montoFiado > 0m)
        {
            if (!dto.ClienteId.HasValue || dto.ClienteId <= 0)
                throw new InvalidOperationException("Seleccioná un cliente para registrar una venta en Cuenta Corriente.");

            const string sqlCli = """
                SELECT saldo_actual, limite_credito, activo
                FROM clientes
                WHERE id = @id
                FOR UPDATE;
                """;
            await using var cmdCli = new NpgsqlCommand(sqlCli, conn, tx);
            cmdCli.Parameters.AddWithValue("id", dto.ClienteId.Value);
            await using var rCli = await cmdCli.ExecuteReaderAsync();
            if (!await rCli.ReadAsync())
                throw new InvalidOperationException($"No existe el cliente #{dto.ClienteId.Value}.");

            clienteSaldoAnterior = rCli.GetDecimal(0);
            var limiteCredito = rCli.GetDecimal(1);
            var activo = rCli.GetBoolean(2);

            if (!activo)
                throw new InvalidOperationException("El cliente seleccionado está inactivo.");

            if (limiteCredito > 0m && (clienteSaldoAnterior + montoFiado) > limiteCredito)
            {
                throw new InvalidOperationException(
                    $"Límite de crédito excedido. Saldo actual: ${clienteSaldoAnterior:N2}, cargo: ${montoFiado:N2}, límite: ${limiteCredito:N2}.");
            }
        }
        else if (dto.ClienteId.HasValue && dto.ClienteId > 0)
        {
            const string sqlCheckCli = "SELECT id FROM clientes WHERE id = @id;";
            await using var cmdCheckCli = new NpgsqlCommand(sqlCheckCli, conn, tx);
            cmdCheckCli.Parameters.AddWithValue("id", dto.ClienteId.Value);
            if (await cmdCheckCli.ExecuteScalarAsync() is null)
                throw new InvalidOperationException($"No existe el cliente #{dto.ClienteId.Value}.");
        }

        // 1. Insertar cabecera de venta
        const string sqlVenta = """
            INSERT INTO ventas (sucursal_id, caja_id, usuario_id, idempotency_key, idempotency_hash, subtotal, descuento, total, cliente_id, monto_recibido, vuelto)
            VALUES (@sucursal_id, @caja_id, @usuario_id, @idempotency_key, @idempotency_hash, @subtotal, @descuento, @total, @cliente_id, @monto_recibido, @vuelto)
            ON CONFLICT (idempotency_key) DO NOTHING
            RETURNING id;
            """;

        await using var cmdVenta = new NpgsqlCommand(sqlVenta, conn, tx);
        cmdVenta.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
        cmdVenta.Parameters.AddWithValue("caja_id", dto.CajaId);
        cmdVenta.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
        cmdVenta.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
        cmdVenta.Parameters.AddWithValue("idempotency_hash", huellaIdempotencia);
        cmdVenta.Parameters.AddWithValue("subtotal", subtotal);
        cmdVenta.Parameters.AddWithValue("descuento", descuentoGeneral);
        cmdVenta.Parameters.AddWithValue("total", total);
        cmdVenta.Parameters.Add(new NpgsqlParameter("cliente_id", NpgsqlDbType.Bigint)
        {
            Value = dto.ClienteId.HasValue && dto.ClienteId > 0 ? dto.ClienteId.Value : DBNull.Value
        });
        cmdVenta.Parameters.AddWithValue("monto_recibido", totalRecibido);
        cmdVenta.Parameters.AddWithValue("vuelto", vuelto);

        var ventaIdObj = await cmdVenta.ExecuteScalarAsync();
        if (ventaIdObj is null)
        {
            await tx.RollbackAsync();
            await using var cmdExisting = new NpgsqlCommand(
                "SELECT id, subtotal, total, COALESCE(vuelto, 0), idempotency_hash FROM ventas WHERE idempotency_key = @idempotency_key;", conn);
            cmdExisting.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
            await using var rExisting = await cmdExisting.ExecuteReaderAsync();
            await rExisting.ReadAsync();
            var existingId = rExisting.GetInt64(0);
            var existingSub = rExisting.GetDecimal(1);
            var existingTot = rExisting.GetDecimal(2);
            var existingVuelto = rExisting.GetDecimal(3);
            var existingHash = rExisting.IsDBNull(4) ? null : rExisting.GetString(4);

            if (!string.IsNullOrWhiteSpace(existingHash) &&
                !string.Equals(existingHash, huellaIdempotencia, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"La clave de idempotencia ya fue utilizada para la venta #{existingId} con un contenido distinto. Consultá el historial de ventas antes de volver a cobrar.");
            }

            return new RegistrarVentaResultadoDto(existingId, existingSub, existingTot, existingVuelto);
        }
        var ventaId = Convert.ToInt64(ventaIdObj);

        // 2. Insertar detalles, movimiento de stock y descontar stock
        const string sqlDetalle = """
            INSERT INTO venta_detalles (venta_id, producto_id, cantidad, precio_unitario, costo_unitario, iva_porcentaje, descuento, subtotal)
            VALUES (@venta_id, @producto_id, @cantidad, @precio_unitario, @costo_unitario, @iva_porcentaje, @descuento, @subtotal);
            """;

        const string sqlMovimiento = """
            INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
            VALUES (@sucursal_id, @producto_id, @usuario_id, 'VENTA', @cantidad, @referencia_id, @motivo);
            """;

        const string sqlStock = """
            INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
            VALUES (@sucursal_id, @producto_id, -@cantidad, now())
            ON CONFLICT (sucursal_id, producto_id)
            DO UPDATE SET cantidad = stock.cantidad - @cantidad,
                          actualizado_en = now();
            """;

        foreach (var item in itemsAutoritativos)
        {
            await using var cmdDet = new NpgsqlCommand(sqlDetalle, conn, tx);
            cmdDet.Parameters.AddWithValue("venta_id", ventaId);
            cmdDet.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdDet.Parameters.AddWithValue("cantidad", item.Cantidad);
            cmdDet.Parameters.AddWithValue("precio_unitario", item.PrecioUnitario);
            cmdDet.Parameters.AddWithValue("costo_unitario", item.CostoUnitario);
            cmdDet.Parameters.AddWithValue("iva_porcentaje", item.IvaPorcentaje);
            cmdDet.Parameters.AddWithValue("descuento", item.Descuento);
            cmdDet.Parameters.AddWithValue("subtotal", item.Subtotal);
            await cmdDet.ExecuteNonQueryAsync();

            await using var cmdMov = new NpgsqlCommand(sqlMovimiento, conn, tx);
            cmdMov.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
            cmdMov.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdMov.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdMov.Parameters.AddWithValue("cantidad", item.Cantidad);
            cmdMov.Parameters.AddWithValue("referencia_id", ventaId);
            cmdMov.Parameters.AddWithValue("motivo", $"Venta #{ventaId}");
            await cmdMov.ExecuteNonQueryAsync();

            await using var cmdStock = new NpgsqlCommand(sqlStock, conn, tx);
            cmdStock.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
            cmdStock.Parameters.AddWithValue("producto_id", item.ProductoId);
            cmdStock.Parameters.AddWithValue("cantidad", item.Cantidad);
            await cmdStock.ExecuteNonQueryAsync();

            await DescontarLotesFefoAsync(conn, tx, item.ProductoId, item.Cantidad);
        }

        // 3. Insertar pagos (efectivo ya neto de vuelto para arqueo exacto)
        const string sqlPago = """
            INSERT INTO pagos (venta_id, medio_pago_id, monto, referencia, tarjeta_id)
            VALUES (@venta_id, @medio_pago_id, @monto, @referencia, @tarjeta_id);
            """;

        foreach (var pago in pagosParaInsertar)
        {
            await using var cmdPago = new NpgsqlCommand(sqlPago, conn, tx);
            cmdPago.Parameters.AddWithValue("venta_id", ventaId);
            cmdPago.Parameters.AddWithValue("medio_pago_id", pago.MedioPagoId);
            cmdPago.Parameters.AddWithValue("monto", pago.Monto);
            cmdPago.Parameters.AddWithValue("referencia", (object?)pago.Referencia ?? DBNull.Value);
            cmdPago.Parameters.Add("tarjeta_id", NpgsqlTypes.NpgsqlDbType.Bigint).Value = (object?)pago.TarjetaId ?? DBNull.Value;
            await cmdPago.ExecuteNonQueryAsync();
        }

        // 4. Registrar cargo en Cuenta Corriente si corresponde
        if (montoFiado > 0m && dto.ClienteId.HasValue)
        {
            var saldoPosterior = clienteSaldoAnterior + montoFiado;
            const string sqlUpdCli = """
                UPDATE clientes
                SET saldo_actual = @saldo,
                    actualizado_en = now()
                WHERE id = @id;
                """;
            await using (var cmdUpd = new NpgsqlCommand(sqlUpdCli, conn, tx))
            {
                cmdUpd.Parameters.AddWithValue("saldo", saldoPosterior);
                cmdUpd.Parameters.AddWithValue("id", dto.ClienteId.Value);
                await cmdUpd.ExecuteNonQueryAsync();
            }

            const string sqlMovCc = """
                INSERT INTO movimientos_cuenta_corriente
                    (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
                VALUES
                    (@cliente_id, @venta_id, @caja_id, @usuario_id, @mp, 'CARGO', @monto, @sa, @sp, @desc);
                """;
            await using var cmdCc = new NpgsqlCommand(sqlMovCc, conn, tx);
            cmdCc.Parameters.AddWithValue("cliente_id", dto.ClienteId.Value);
            cmdCc.Parameters.AddWithValue("venta_id", ventaId);
            cmdCc.Parameters.AddWithValue("caja_id", dto.CajaId);
            cmdCc.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdCc.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
            cmdCc.Parameters.AddWithValue("monto", montoFiado);
            cmdCc.Parameters.AddWithValue("sa", clienteSaldoAnterior);
            cmdCc.Parameters.AddWithValue("sp", saldoPosterior);
            cmdCc.Parameters.AddWithValue("desc", $"Venta fiada #{ventaId}");
            await cmdCc.ExecuteNonQueryAsync();

            await using var cmdSetSaldoV = new NpgsqlCommand(
                "UPDATE ventas SET saldo_pendiente_cc = @m WHERE id = @vid;", conn, tx);
            cmdSetSaldoV.Parameters.AddWithValue("m", montoFiado);
            cmdSetSaldoV.Parameters.AddWithValue("vid", ventaId);
            await cmdSetSaldoV.ExecuteNonQueryAsync();
        }

        if (alertasStockNegativo.Count > 0)
        {
            const string sqlAud = """
                INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle)
                VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'POS'), 'VENTA_STOCK_NEGATIVO', 'VENTAS', @vid, @det);
                """;
            await using var cmdAud = new NpgsqlCommand(sqlAud, conn, tx);
            cmdAud.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdAud.Parameters.AddWithValue("vid", ventaId.ToString());
            cmdAud.Parameters.AddWithValue("det", string.Join(" | ", alertasStockNegativo));
            await cmdAud.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return new RegistrarVentaResultadoDto(ventaId, subtotal, total, vuelto);
    }

    private static async Task DescontarLotesFefoAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, long productoId, decimal cantidad)
    {
        var lotes = new List<LoteDisponibleFefo>();
        const string sqlLotes = """
            SELECT id, fecha_vencimiento, cantidad_actual
            FROM public.lotes_productos
            WHERE producto_id = @pid AND activo = TRUE AND cantidad_actual > 0
            ORDER BY fecha_vencimiento ASC, id ASC
            FOR UPDATE;
            """;

        await using (var cmd = new NpgsqlCommand(sqlLotes, conn, tx))
        {
            cmd.Parameters.AddWithValue("pid", productoId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                lotes.Add(new LoteDisponibleFefo(r.GetInt64(0), DateOnly.FromDateTime(r.GetDateTime(1)), r.GetDecimal(2)));
        }

        if (lotes.Count == 0) return;

        var consumos = FefoAllocator.DistribuirConsumo(lotes, cantidad);
        foreach (var c in consumos)
        {
            await using var cmdUpd = new NpgsqlCommand("""
                UPDATE public.lotes_productos
                SET cantidad_actual = GREATEST(0, cantidad_actual - @cant)
                WHERE id = @id;
                """, conn, tx);
            cmdUpd.Parameters.AddWithValue("cant", c.CantidadConsumida);
            cmdUpd.Parameters.AddWithValue("id", c.LoteId);
            await cmdUpd.ExecuteNonQueryAsync();
        }
    }

    private static async Task ActualizarSaldoYRegistrarReversionAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        long clienteId, long ventaId, long usuarioId,
        decimal monto, decimal saldoAnterior, decimal saldoPosterior, string descripcion)
    {
        const string sqlUpdCli = "UPDATE clientes SET saldo_actual = @s, actualizado_en = now() WHERE id = @id;";
        await using (var cmdUpd = new NpgsqlCommand(sqlUpdCli, conn, tx))
        {
            cmdUpd.Parameters.AddWithValue("s", saldoPosterior);
            cmdUpd.Parameters.AddWithValue("id", clienteId);
            await cmdUpd.ExecuteNonQueryAsync();
        }

        const string sqlMovCc = """
            INSERT INTO movimientos_cuenta_corriente
                (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
            VALUES
                (@cliente_id, @venta_id, NULL, @usuario_id, @mp, 'REVERSION', @monto, @sa, @sp, @desc);
            """;
        await using var cmdCc = new NpgsqlCommand(sqlMovCc, conn, tx);
        cmdCc.Parameters.AddWithValue("cliente_id", clienteId);
        cmdCc.Parameters.AddWithValue("venta_id", ventaId);
        cmdCc.Parameters.AddWithValue("usuario_id", usuarioId);
        cmdCc.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
        cmdCc.Parameters.AddWithValue("monto", monto);
        cmdCc.Parameters.AddWithValue("sa", saldoAnterior);
        cmdCc.Parameters.AddWithValue("sp", saldoPosterior);
        cmdCc.Parameters.AddWithValue("desc", descripcion);
        await cmdCc.ExecuteNonQueryAsync();

        await using var cmdClearSaldoV = new NpgsqlCommand(
            "UPDATE ventas SET saldo_pendiente_cc = 0 WHERE id = @vid;", conn, tx);
        cmdClearSaldoV.Parameters.AddWithValue("vid", ventaId);
        await cmdClearSaldoV.ExecuteNonQueryAsync();
    }

    private static async Task<long> ResolverYValidarCajaAbiertaPropiaAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        long? cajaId, long usuarioId, long sucursalId, string mensajeSinCaja)
    {
        if (cajaId.HasValue && cajaId.Value > 0)
        {
            const string sqlCajaActual = "SELECT estado, sucursal_id, usuario_id FROM cajas WHERE id = @cid FOR SHARE;";
            await using var cmdCajaAct = new NpgsqlCommand(sqlCajaActual, conn, tx);
            cmdCajaAct.Parameters.AddWithValue("cid", cajaId.Value);
            await using var rAct = await cmdCajaAct.ExecuteReaderAsync();
            if (!await rAct.ReadAsync())
                throw new InvalidOperationException("La caja indicada no existe.");

            var estAct = rAct.GetString(0);
            var sucAct = rAct.GetInt64(1);
            var usrAct = rAct.GetInt64(2);
            if (!string.Equals(estAct, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La caja indicada no está abierta.");
            if (sucAct != sucursalId)
                throw new InvalidOperationException("La caja indicada no pertenece a la sucursal de la venta.");
            if (usrAct != usuarioId)
                throw new UnauthorizedAccessException($"No podés registrar el egreso en la caja #{cajaId.Value} porque pertenece a otro usuario.");

            return cajaId.Value;
        }

        const string sqlCajaUsuario = """
            SELECT id
            FROM cajas
            WHERE usuario_id = @uid AND sucursal_id = @suc AND estado = 'ABIERTA'
            ORDER BY id DESC
            LIMIT 1
            FOR SHARE;
            """;
        await using var cmdCajaUsr = new NpgsqlCommand(sqlCajaUsuario, conn, tx);
        cmdCajaUsr.Parameters.AddWithValue("uid", usuarioId);
        cmdCajaUsr.Parameters.AddWithValue("suc", sucursalId);
        var found = await cmdCajaUsr.ExecuteScalarAsync();
        if (found is null || found == DBNull.Value)
            throw new InvalidOperationException(mensajeSinCaja);

        return Convert.ToInt64(found);
    }

    private static async Task ReponerLoteActivoAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, long productoId, decimal cantidad)
    {
        const string sqlFind = """
            SELECT id
            FROM public.lotes_productos
            WHERE producto_id = @pid AND activo = TRUE
            ORDER BY fecha_vencimiento DESC, id DESC
            LIMIT 1
            FOR UPDATE;
            """;
        await using var cmdFind = new NpgsqlCommand(sqlFind, conn, tx);
        cmdFind.Parameters.AddWithValue("pid", productoId);
        var loteIdObj = await cmdFind.ExecuteScalarAsync();
        if (loteIdObj is null || loteIdObj == DBNull.Value) return;

        await using var cmdUpd = new NpgsqlCommand(
            "UPDATE public.lotes_productos SET cantidad_actual = cantidad_actual + @cant WHERE id = @id;", conn, tx);
        cmdUpd.Parameters.AddWithValue("cant", cantidad);
        cmdUpd.Parameters.AddWithValue("id", Convert.ToInt64(loteIdObj));
        await cmdUpd.ExecuteNonQueryAsync();
    }

    public async Task<SupermercadoERP.Application.Offline.SincronizarVentaOfflineResultadoDto> SincronizarVentaOfflineAsync(
        SupermercadoERP.Application.Offline.SincronizarVentaOfflineRequestDto req)
    {
        var dto = req.Venta;
        if (dto.IdempotencyKey == Guid.Empty)
            throw new InvalidOperationException("Toda venta offline requiere un idempotency_key único para garantizar idempotencia.");

        if (dto.Items.Count == 0 || dto.Pagos.Count == 0)
            throw new InvalidOperationException("La venta offline debe contener al menos un ítem y un pago.");

        if (dto.Pagos.Any(p => p.MedioPagoId == MedioPagoCuentaCorriente))
            throw new InvalidOperationException("No se permiten cobros en Cuenta Corriente durante modo offline.");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // 1. Idempotencia estricta: si ya existe en ventas, devolver YA_SINCRONIZADA sin duplicar
        await using (var cmdIdemp = new NpgsqlCommand(
            "SELECT id FROM public.ventas WHERE idempotency_key = @k;", conn, tx))
        {
            cmdIdemp.Parameters.AddWithValue("k", dto.IdempotencyKey);
            var existingObj = await cmdIdemp.ExecuteScalarAsync();
            if (existingObj is not null && existingObj != DBNull.Value)
            {
                await tx.CommitAsync();
                var existId = Convert.ToInt64(existingObj);
                return new SupermercadoERP.Application.Offline.SincronizarVentaOfflineResultadoDto(
                    "YA_SINCRONIZADA", existId, null, $"Venta offline ya sincronizada previamente como Venta #{existId}.");
            }
        }

        var subtotal = dto.Items.Sum(i => Math.Max(0m, (i.Cantidad * i.PrecioUnitario) - i.Descuento));
        var total = Math.Max(0m, subtotal - dto.Descuento);

        // 2. Validar caja abierta original (si fue cerrada remotamente mientras la terminal estaba offline -> CONFLICTO)
        string? cajaEstado = null;
        long cajaUsuarioId = 0;
        await using (var cmdCaja = new NpgsqlCommand(
            "SELECT estado, usuario_id FROM public.cajas WHERE id = @cid FOR SHARE;", conn, tx))
        {
            cmdCaja.Parameters.AddWithValue("cid", dto.CajaId);
            await using var rc = await cmdCaja.ExecuteReaderAsync();
            if (await rc.ReadAsync())
            {
                cajaEstado = rc.GetString(0);
                cajaUsuarioId = rc.GetInt64(1);
            }
        }

        if (!string.Equals(cajaEstado, "ABIERTA", StringComparison.OrdinalIgnoreCase) || cajaUsuarioId != dto.UsuarioId)
        {
            var motivoConf = cajaEstado is null
                ? $"La caja #{dto.CajaId} no existe."
                : !string.Equals(cajaEstado, "ABIERTA", StringComparison.OrdinalIgnoreCase)
                    ? $"La caja #{dto.CajaId} fue cerrada antes de sincronizar la venta offline."
                    : $"La caja #{dto.CajaId} pertenece al usuario #{cajaUsuarioId} y no al usuario #{dto.UsuarioId}.";

            var payloadJson = System.Text.Json.JsonSerializer.Serialize(req);
            long conflictoId;
            await using (var cmdConf = new NpgsqlCommand("""
                INSERT INTO public.conflictos_offline
                    (terminal_nombre, usuario_id, caja_id_original, idempotency_key, payload_json, total_estimado, motivo)
                VALUES (@term, @uid, @cid, @key, @payload, @total, @motivo)
                ON CONFLICT (idempotency_key) DO UPDATE SET motivo = EXCLUDED.motivo
                RETURNING id;
                """, conn, tx))
            {
                cmdConf.Parameters.AddWithValue("term", string.IsNullOrWhiteSpace(req.TerminalNombre) ? "Caja" : req.TerminalNombre.Trim());
                cmdConf.Parameters.AddWithValue("uid", dto.UsuarioId);
                cmdConf.Parameters.AddWithValue("cid", dto.CajaId);
                cmdConf.Parameters.AddWithValue("key", dto.IdempotencyKey);
                cmdConf.Parameters.AddWithValue("payload", payloadJson);
                cmdConf.Parameters.AddWithValue("total", total);
                cmdConf.Parameters.AddWithValue("motivo", motivoConf);
                conflictoId = Convert.ToInt64(await cmdConf.ExecuteScalarAsync());
            }

            await using (var cmdAudC = new NpgsqlCommand("""
                INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle, terminal_nombre)
                VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'POS'), 'VENTA_OFFLINE_CONFLICTO_CAJA', 'VENTAS', @eid, @det, @term);
                """, conn, tx))
            {
                cmdAudC.Parameters.AddWithValue("uid", dto.UsuarioId);
                cmdAudC.Parameters.AddWithValue("eid", conflictoId.ToString());
                cmdAudC.Parameters.AddWithValue("det", $"Conflicto offline #{conflictoId}: {motivoConf} (Total ${total:N2})");
                cmdAudC.Parameters.AddWithValue("term", string.IsNullOrWhiteSpace(req.TerminalNombre) ? "Caja" : req.TerminalNombre.Trim());
                await cmdAudC.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return new SupermercadoERP.Application.Offline.SincronizarVentaOfflineResultadoDto(
                "CONFLICTO", null, conflictoId, motivoConf);
        }

        // 3. Evaluar alertas de precio/activo y stock (aceptando precio capturado y permitiendo stock negativo auditado)
        var alertas = new List<string>();
        var alertasStockNeg = new List<string>();
        var alertasPrecio = new List<string>();

        decimal totalRecibido = dto.Pagos.Sum(p => p.Monto);
        decimal montoEfectivoRecibido = dto.Pagos.Where(p => p.MedioPagoId == 1).Sum(p => p.Monto);
        decimal montoNoEfectivo = totalRecibido - montoEfectivoRecibido;
        decimal vuelto = montoEfectivoRecibido > 0m && totalRecibido > total && montoNoEfectivo <= total
            ? Math.Round(totalRecibido - total, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var idempHash = CalcularHuellaIdempotencia(dto);

        foreach (var item in dto.Items)
        {
            await using var cmdProd = new NpgsqlCommand(
                "SELECT descripcion, precio_venta, activo FROM public.productos WHERE id = @pid;", conn, tx);
            cmdProd.Parameters.AddWithValue("pid", item.ProductoId);
            await using var rp = await cmdProd.ExecuteReaderAsync();
            if (await rp.ReadAsync())
            {
                var desc = rp.GetString(0);
                var precioActual = rp.GetDecimal(1);
                var activo = rp.GetBoolean(2);
                if (!activo)
                    alertasPrecio.Add($"Producto #{item.ProductoId} ('{desc}') desactivado durante corte");
                if (Math.Abs(precioActual - item.PrecioUnitario) >= 0.01m)
                    alertasPrecio.Add($"Precio cambiado en '{desc}': cobrado ${item.PrecioUnitario:N2} vs catálogo ${precioActual:N2}");
            }
        }

        long ventaId;
        await using (var cmdV = new NpgsqlCommand("""
            INSERT INTO public.ventas
                (sucursal_id, caja_id, usuario_id, cliente_id, subtotal, descuento, total,
                 monto_recibido, vuelto, estado, idempotency_key, idempotency_hash,
                 origen_offline, fecha_hora_local)
            VALUES
                (@suc, @caja, @uid, @cli, @sub, @desc, @tot,
                 @rec, @vuelto, 'COMPLETADA', @key, @hash,
                 TRUE, @flocal)
            RETURNING id;
            """, conn, tx))
        {
            cmdV.Parameters.AddWithValue("suc", dto.SucursalId);
            cmdV.Parameters.AddWithValue("caja", dto.CajaId);
            cmdV.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdV.Parameters.Add(new NpgsqlParameter("cli", NpgsqlDbType.Bigint) { Value = dto.ClienteId.HasValue ? dto.ClienteId.Value : DBNull.Value });
            cmdV.Parameters.AddWithValue("sub", subtotal);
            cmdV.Parameters.AddWithValue("desc", dto.Descuento);
            cmdV.Parameters.AddWithValue("tot", total);
            cmdV.Parameters.AddWithValue("rec", totalRecibido);
            cmdV.Parameters.AddWithValue("vuelto", vuelto);
            cmdV.Parameters.AddWithValue("key", dto.IdempotencyKey);
            cmdV.Parameters.AddWithValue("hash", idempHash);
            cmdV.Parameters.AddWithValue("flocal", req.FechaHoraLocal);
            ventaId = Convert.ToInt64(await cmdV.ExecuteScalarAsync());
        }

        foreach (var item in dto.Items)
        {
            var subItem = Math.Max(0m, (item.Cantidad * item.PrecioUnitario) - item.Descuento);
            await using (var cmdDet = new NpgsqlCommand("""
                INSERT INTO public.venta_detalles
                    (venta_id, producto_id, cantidad, precio_unitario, costo_unitario, iva_porcentaje, descuento, subtotal)
                VALUES (@vid, @pid, @cant, @pu, @cu, @iva, @desc, @sub);
                """, conn, tx))
            {
                cmdDet.Parameters.AddWithValue("vid", ventaId);
                cmdDet.Parameters.AddWithValue("pid", item.ProductoId);
                cmdDet.Parameters.AddWithValue("cant", item.Cantidad);
                cmdDet.Parameters.AddWithValue("pu", item.PrecioUnitario);
                cmdDet.Parameters.AddWithValue("cu", item.CostoUnitario);
                cmdDet.Parameters.AddWithValue("iva", item.IvaPorcentaje);
                cmdDet.Parameters.AddWithValue("desc", item.Descuento);
                cmdDet.Parameters.AddWithValue("sub", subItem);
                await cmdDet.ExecuteNonQueryAsync();
            }

            // Descontar stock permitiendo negativo (mercadería ya entregada en modo offline)
            decimal nuevoStock;
            await using (var cmdStk = new NpgsqlCommand("""
                INSERT INTO public.stock (sucursal_id, producto_id, cantidad)
                VALUES (@suc, @pid, -@cant)
                ON CONFLICT (sucursal_id, producto_id)
                DO UPDATE SET cantidad = stock.cantidad - @cant, actualizado_en = NOW()
                RETURNING cantidad;
                """, conn, tx))
            {
                cmdStk.Parameters.AddWithValue("suc", dto.SucursalId);
                cmdStk.Parameters.AddWithValue("pid", item.ProductoId);
                cmdStk.Parameters.AddWithValue("cant", item.Cantidad);
                nuevoStock = Convert.ToDecimal(await cmdStk.ExecuteScalarAsync());
            }

            if (nuevoStock < 0m)
                alertasStockNeg.Add($"Prod #{item.ProductoId} quedó en stock {nuevoStock:0.###}");

            await using (var cmdMov = new NpgsqlCommand("""
                INSERT INTO public.movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, motivo)
                VALUES (@suc, @pid, @uid, 'VENTA', @cant, @mot);
                """, conn, tx))
            {
                cmdMov.Parameters.AddWithValue("suc", dto.SucursalId);
                cmdMov.Parameters.AddWithValue("pid", item.ProductoId);
                cmdMov.Parameters.AddWithValue("uid", dto.UsuarioId);
                cmdMov.Parameters.AddWithValue("cant", -item.Cantidad);
                cmdMov.Parameters.AddWithValue("mot", $"Venta offline #{ventaId} (seq {req.SecuenciaLocal})");
                await cmdMov.ExecuteNonQueryAsync();
            }

            await DescontarLotesFefoAsync(conn, tx, item.ProductoId, item.Cantidad);
        }

        // Registrar pagos descontando el vuelto del pago en efectivo (consistente con arqueo)
        var vueltoPendiente = vuelto;
        foreach (var p in dto.Pagos)
        {
            var montoNeto = p.Monto;
            if (p.MedioPagoId == 1 && vueltoPendiente > 0m)
            {
                var descontar = Math.Min(montoNeto, vueltoPendiente);
                montoNeto -= descontar;
                vueltoPendiente -= descontar;
            }
            if (montoNeto <= 0m) continue;

            await using var cmdPag = new NpgsqlCommand("""
                INSERT INTO public.pagos (venta_id, medio_pago_id, monto, tarjeta_id)
                VALUES (@vid, @mp, @monto, @tid);
                """, conn, tx);
            cmdPag.Parameters.AddWithValue("vid", ventaId);
            cmdPag.Parameters.AddWithValue("mp", p.MedioPagoId);
            cmdPag.Parameters.AddWithValue("monto", montoNeto);
            cmdPag.Parameters.Add(new NpgsqlParameter("tid", NpgsqlDbType.Bigint) { Value = p.TarjetaId.HasValue ? p.TarjetaId.Value : DBNull.Value });
            await cmdPag.ExecuteNonQueryAsync();
        }

        alertas.AddRange(alertasStockNeg);
        alertas.AddRange(alertasPrecio);

        if (alertas.Count > 0)
        {
            await using var cmdUpdAl = new NpgsqlCommand(
                "UPDATE public.ventas SET alerta_offline = @al WHERE id = @vid;", conn, tx);
            cmdUpdAl.Parameters.AddWithValue("al", string.Join(" | ", alertas));
            cmdUpdAl.Parameters.AddWithValue("vid", ventaId);
            await cmdUpdAl.ExecuteNonQueryAsync();
        }

        var term = string.IsNullOrWhiteSpace(req.TerminalNombre) ? $"Caja #{dto.CajaId}" : req.TerminalNombre.Trim();
        await using (var cmdAudSync = new NpgsqlCommand("""
            INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle, terminal_nombre)
            VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'POS'), 'SINCRONIZACION_OFFLINE', 'VENTAS', @vid, @det, @term);
            """, conn, tx))
        {
            cmdAudSync.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdAudSync.Parameters.AddWithValue("vid", ventaId.ToString());
            cmdAudSync.Parameters.AddWithValue("det", $"Venta #{ventaId} sincronizada desde modo offline (local {req.FechaHoraLocal:dd/MM/yyyy HH:mm:ss}, seq {req.SecuenciaLocal}, total ${total:N2})");
            cmdAudSync.Parameters.AddWithValue("term", term);
            await cmdAudSync.ExecuteNonQueryAsync();
        }

        if (alertasStockNeg.Count > 0)
        {
            await using var cmdAudS = new NpgsqlCommand("""
                INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle, terminal_nombre)
                VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'POS'), 'VENTA_OFFLINE_STOCK_NEGATIVO', 'VENTAS', @vid, @det, @term);
                """, conn, tx);
            cmdAudS.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdAudS.Parameters.AddWithValue("vid", ventaId.ToString());
            cmdAudS.Parameters.AddWithValue("det", string.Join(" | ", alertasStockNeg));
            cmdAudS.Parameters.AddWithValue("term", term);
            await cmdAudS.ExecuteNonQueryAsync();
        }

        if (alertasPrecio.Count > 0)
        {
            await using var cmdAudP = new NpgsqlCommand("""
                INSERT INTO public.auditoria_eventos (usuario_id, usuario_nombre, accion, entidad, entidad_id, detalle, terminal_nombre)
                VALUES (@uid, COALESCE((SELECT username FROM public.usuarios WHERE id = @uid), 'POS'), 'VENTA_OFFLINE_PRECIO_DIF', 'VENTAS', @vid, @det, @term);
                """, conn, tx);
            cmdAudP.Parameters.AddWithValue("uid", dto.UsuarioId);
            cmdAudP.Parameters.AddWithValue("vid", ventaId.ToString());
            cmdAudP.Parameters.AddWithValue("det", string.Join(" | ", alertasPrecio));
            cmdAudP.Parameters.AddWithValue("term", term);
            await cmdAudP.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return new SupermercadoERP.Application.Offline.SincronizarVentaOfflineResultadoDto(
            "SINCRONIZADA", ventaId, null,
            alertas.Count > 0
                ? $"Venta #{ventaId} sincronizada con {alertas.Count} alerta(s) auditada(s)."
                : $"Venta #{ventaId} sincronizada correctamente.",
            alertas.Count > 0 ? alertas : null);
    }

    public async Task<List<SupermercadoERP.Application.Offline.ConflictoOfflineDto>> ListarConflictosOfflineAsync(string? estado = null)
    {
        var lista = new List<SupermercadoERP.Application.Offline.ConflictoOfflineDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var filtroEstado = string.IsNullOrWhiteSpace(estado) ? "" : "WHERE c.estado = @estado";
        await using var cmd = new NpgsqlCommand($"""
            SELECT c.id, c.terminal_nombre, c.usuario_id, COALESCE(u.username, 'POS'),
                   c.caja_id_original, c.idempotency_key, c.total_estimado,
                   c.motivo, c.estado, c.observacion_resolucion, c.creado_en, c.resuelto_en
            FROM public.conflictos_offline c
            LEFT JOIN public.usuarios u ON u.id = c.usuario_id
            {filtroEstado}
            ORDER BY c.creado_en DESC, c.id DESC
            LIMIT 200;
            """, conn);
        if (!string.IsNullOrWhiteSpace(estado))
            cmd.Parameters.AddWithValue("estado", estado.Trim().ToUpperInvariant());

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new SupermercadoERP.Application.Offline.ConflictoOfflineDto(
                r.GetInt64(0),
                r.GetString(1),
                r.GetInt64(2),
                r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt64(4),
                r.GetGuid(5),
                r.GetDecimal(6),
                r.GetString(7),
                r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.GetFieldValue<DateTimeOffset>(10),
                r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11)));
        }

        return lista;
    }

    public async Task<bool> ResolverConflictoOfflineAsync(long conflictoId, long usuarioId, string accion, string? observacion = null)
    {
        var acc = (accion ?? string.Empty).Trim().ToUpperInvariant();
        if (acc != "RESUELTO" && acc != "DESCARTADO")
            throw new InvalidOperationException("Acción inválida. Valores permitidos: RESUELTO o DESCARTADO.");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.conflictos_offline
            SET estado = @acc,
                resuelto_por_usuario_id = @uid,
                observacion_resolucion = @obs,
                resuelto_en = NOW()
            WHERE id = @id AND estado = 'PENDIENTE';
            """, conn);
        cmd.Parameters.AddWithValue("acc", acc);
        cmd.Parameters.AddWithValue("uid", usuarioId);
        cmd.Parameters.AddWithValue("obs", string.IsNullOrWhiteSpace(observacion) ? DBNull.Value : observacion.Trim());
        cmd.Parameters.AddWithValue("id", conflictoId);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
