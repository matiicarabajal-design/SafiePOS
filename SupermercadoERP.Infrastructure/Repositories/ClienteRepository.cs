using Npgsql;
using NpgsqlTypes;
using SupermercadoERP.Application.Clientes;

namespace SupermercadoERP.Infrastructure.Repositories;

public class ClienteRepository : IClienteRepository
{
    private readonly string _connectionString;

    public ClienteRepository(string connectionString)
    {
        _connectionString = connectionString;
    }

    private static ClienteDto MapearCliente(NpgsqlDataReader r) => new(
        Id: r.GetInt64(0),
        Nombre: r.GetString(1),
        DniCuit: r.IsDBNull(2) ? null : r.GetString(2),
        Telefono: r.IsDBNull(3) ? null : r.GetString(3),
        Email: r.IsDBNull(4) ? null : r.GetString(4),
        Direccion: r.IsDBNull(5) ? null : r.GetString(5),
        LimiteCredito: r.GetDecimal(6),
        SaldoActual: r.GetDecimal(7),
        Activo: r.GetBoolean(8),
        CreadoEn: r.GetFieldValue<DateTimeOffset>(9)
    );

    public async Task<List<ClienteDto>> ObtenerTodosAsync(bool incluirInactivos = false, string? buscar = null)
    {
        var lista = new List<ClienteDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var filtroBuscar = string.IsNullOrWhiteSpace(buscar)
            ? ""
            : "AND (nombre ILIKE @q OR COALESCE(dni_cuit, '') ILIKE @q OR COALESCE(telefono, '') ILIKE @q)";
        var filtroActivo = incluirInactivos ? "" : "AND activo = true";

        var sql = $"""
            SELECT id, nombre, dni_cuit, telefono, email, direccion, limite_credito, saldo_actual, activo, creado_en
            FROM clientes
            WHERE 1 = 1
              {filtroActivo}
              {filtroBuscar}
            ORDER BY saldo_actual DESC, nombre ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        if (!string.IsNullOrWhiteSpace(buscar))
            cmd.Parameters.AddWithValue("q", $"%{buscar.Trim()}%");

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            lista.Add(MapearCliente(r));

        return lista;
    }

    public async Task<ClienteDto?> ObtenerPorIdAsync(long id)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT id, nombre, dni_cuit, telefono, email, direccion, limite_credito, saldo_actual, activo, creado_en
            FROM clientes
            WHERE id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);

        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? MapearCliente(r) : null;
    }

    public async Task<long> CrearAsync(CrearClienteDto dto)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            INSERT INTO clientes (nombre, dni_cuit, telefono, email, direccion, limite_credito)
            VALUES (@nombre, @dni_cuit, @telefono, @email, @direccion, @limite_credito)
            RETURNING id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("nombre", dto.Nombre.Trim());
        cmd.Parameters.Add(new NpgsqlParameter("dni_cuit", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.DniCuit) });
        cmd.Parameters.Add(new NpgsqlParameter("telefono", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Telefono) });
        cmd.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Email) });
        cmd.Parameters.Add(new NpgsqlParameter("direccion", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Direccion) });
        cmd.Parameters.AddWithValue("limite_credito", dto.LimiteCredito);

        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> ActualizarAsync(long id, ActualizarClienteDto dto)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        if (!dto.Activo)
        {
            const string sqlSaldo = "SELECT saldo_actual FROM clientes WHERE id = @id;";
            await using var cmdSaldo = new NpgsqlCommand(sqlSaldo, conn);
            cmdSaldo.Parameters.AddWithValue("id", id);
            var saldoObj = await cmdSaldo.ExecuteScalarAsync();
            if (saldoObj is null) return false;
            var saldoActual = Convert.ToDecimal(saldoObj);
            if (saldoActual > 0m)
                throw new InvalidOperationException("No podés desactivar un cliente con deuda pendiente en cuenta corriente.");
            if (saldoActual < 0m)
                throw new InvalidOperationException("No podés desactivar un cliente que tiene saldo a favor pendiente en cuenta corriente.");
        }

        const string sql = """
            UPDATE clientes
            SET nombre = @nombre,
                dni_cuit = @dni_cuit,
                telefono = @telefono,
                email = @email,
                direccion = @direccion,
                limite_credito = @limite_credito,
                activo = @activo,
                actualizado_en = now()
            WHERE id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("nombre", dto.Nombre.Trim());
        cmd.Parameters.Add(new NpgsqlParameter("dni_cuit", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.DniCuit) });
        cmd.Parameters.Add(new NpgsqlParameter("telefono", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Telefono) });
        cmd.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Email) });
        cmd.Parameters.Add(new NpgsqlParameter("direccion", NpgsqlDbType.Varchar) { Value = NormalizarOpcional(dto.Direccion) });
        cmd.Parameters.AddWithValue("limite_credito", dto.LimiteCredito);
        cmd.Parameters.AddWithValue("activo", dto.Activo);

        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> EliminarAsync(long id)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sqlSaldo = "SELECT saldo_actual FROM clientes WHERE id = @id;";
        await using (var cmdSaldo = new NpgsqlCommand(sqlSaldo, conn))
        {
            cmdSaldo.Parameters.AddWithValue("id", id);
            var saldoObj = await cmdSaldo.ExecuteScalarAsync();
            if (saldoObj is null) return false;
            var saldoActual = Convert.ToDecimal(saldoObj);
            if (saldoActual > 0m)
                throw new InvalidOperationException("No podés dar de baja un cliente con deuda pendiente.");
            if (saldoActual < 0m)
                throw new InvalidOperationException("No podés dar de baja un cliente que tiene saldo a favor pendiente.");
        }

        const string sql = """
            UPDATE clientes
            SET activo = false,
                actualizado_en = now()
            WHERE id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<List<MovimientoCuentaCorrienteDto>> ObtenerMovimientosAsync(long clienteId, int limite = 100)
    {
        var lista = new List<MovimientoCuentaCorrienteDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT m.id, m.cliente_id, m.venta_id, m.caja_id, u.username, mp.nombre,
                   m.tipo, m.monto, m.saldo_anterior, m.saldo_posterior, m.descripcion, m.creado_en
            FROM movimientos_cuenta_corriente m
            INNER JOIN usuarios u ON u.id = m.usuario_id
            LEFT JOIN medios_pago mp ON mp.id = m.medio_pago_id
            WHERE m.cliente_id = @cliente_id
            ORDER BY m.creado_en DESC, m.id DESC
            LIMIT @limite;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("cliente_id", clienteId);
        cmd.Parameters.AddWithValue("limite", Math.Clamp(limite, 1, 500));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new MovimientoCuentaCorrienteDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.IsDBNull(2) ? null : r.GetInt64(2),
                r.IsDBNull(3) ? null : r.GetInt64(3),
                r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.GetString(6),
                r.GetDecimal(7),
                r.GetDecimal(8),
                r.GetDecimal(9),
                r.GetString(10),
                r.GetFieldValue<DateTimeOffset>(11)
            ));
        }

        return lista;
    }

    public async Task<List<ComprobantePendienteClienteDto>> ObtenerComprobantesPendientesAsync(long clienteId)
    {
        var lista = new List<ComprobantePendienteClienteDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT v.id,
                   v.creado_en,
                   v.total,
                   COALESCE((SELECT SUM(p.monto) FROM pagos p WHERE p.venta_id = v.id AND p.medio_pago_id = 6), v.saldo_pendiente_cc) AS monto_fiado,
                   v.saldo_pendiente_cc
            FROM ventas v
            WHERE v.cliente_id = @cid
              AND v.estado = 'COMPLETADA'
              AND v.saldo_pendiente_cc > 0
            ORDER BY v.creado_en ASC, v.id ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("cid", clienteId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var montoFiado = r.GetDecimal(3);
            var saldoPend = r.GetDecimal(4);
            var estado = saldoPend >= montoFiado ? "PENDIENTE" : "PARCIAL";
            lista.Add(new ComprobantePendienteClienteDto(
                r.GetInt64(0),
                r.GetFieldValue<DateTimeOffset>(1),
                r.GetDecimal(2),
                montoFiado,
                saldoPend,
                estado));
        }

        return lista;
    }

    public async Task<MovimientoClienteResultadoDto> RegistrarPagoAsync(RegistrarPagoClienteDto dto)
    {
        if (dto.MedioPagoId == 6)
            throw new InvalidOperationException("No podés saldar una cuenta corriente usando Cuenta Corriente como medio de pago.");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        if (dto.CajaId.HasValue)
        {
            const string sqlCaja = "SELECT estado FROM cajas WHERE id = @caja_id FOR UPDATE;";
            await using var cmdCaja = new NpgsqlCommand(sqlCaja, conn, tx);
            cmdCaja.Parameters.AddWithValue("caja_id", dto.CajaId.Value);
            var estado = await cmdCaja.ExecuteScalarAsync() as string;
            if (!string.Equals(estado, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La caja indicada no está abierta.");
        }

        decimal saldoAnterior;
        const string sqlLock = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
        await using (var cmdLock = new NpgsqlCommand(sqlLock, conn, tx))
        {
            cmdLock.Parameters.AddWithValue("id", dto.ClienteId);
            var obj = await cmdLock.ExecuteScalarAsync();
            if (obj is null)
                throw new InvalidOperationException($"No existe el cliente #{dto.ClienteId}.");
            saldoAnterior = Convert.ToDecimal(obj);
        }

        if (saldoAnterior <= 0m)
            throw new InvalidOperationException("Este cliente no registra deuda pendiente.");

        if (dto.Monto > saldoAnterior)
            throw new InvalidOperationException($"El pago (${dto.Monto:N2}) supera la deuda actual (${saldoAnterior:N2}).");

        var saldoPosterior = saldoAnterior - dto.Monto;
        var descripcion = string.IsNullOrWhiteSpace(dto.Descripcion)
            ? "Pago a cuenta corriente"
            : dto.Descripcion.Trim();
        if (descripcion.Length > 250) descripcion = descripcion[..250];

        const string sqlUpd = """
            UPDATE clientes
            SET saldo_actual = @saldo,
                actualizado_en = now()
            WHERE id = @id;
            """;
        await using (var cmdUpd = new NpgsqlCommand(sqlUpd, conn, tx))
        {
            cmdUpd.Parameters.AddWithValue("saldo", saldoPosterior);
            cmdUpd.Parameters.AddWithValue("id", dto.ClienteId);
            await cmdUpd.ExecuteNonQueryAsync();
        }

        const string sqlIns = """
            INSERT INTO movimientos_cuenta_corriente
                (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
            VALUES
                (@cliente_id, NULL, @caja_id, @usuario_id, @medio_pago_id, 'PAGO', @monto, @saldo_anterior, @saldo_posterior, @descripcion)
            RETURNING id;
            """;
        long movId;
        await using (var cmdIns = new NpgsqlCommand(sqlIns, conn, tx))
        {
            cmdIns.Parameters.AddWithValue("cliente_id", dto.ClienteId);
            cmdIns.Parameters.Add(new NpgsqlParameter("caja_id", NpgsqlDbType.Bigint) { Value = dto.CajaId.HasValue ? dto.CajaId.Value : DBNull.Value });
            cmdIns.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
            cmdIns.Parameters.AddWithValue("medio_pago_id", dto.MedioPagoId);
            cmdIns.Parameters.AddWithValue("monto", dto.Monto);
            cmdIns.Parameters.AddWithValue("saldo_anterior", saldoAnterior);
            cmdIns.Parameters.AddWithValue("saldo_posterior", saldoPosterior);
            cmdIns.Parameters.AddWithValue("descripcion", descripcion);
            movId = Convert.ToInt64(await cmdIns.ExecuteScalarAsync());
        }

        // Imputación por comprobante: explícita (si el usuario eligió facturas) o FIFO automático por defecto
        var imputaciones = dto.Imputaciones?.Where(i => i.Monto > 0m).ToList();
        if (imputaciones is { Count: > 0 })
        {
            var sumaImp = imputaciones.Sum(i => i.Monto);
            if (sumaImp > dto.Monto)
                throw new InvalidOperationException($"La suma imputada (${sumaImp:N2}) supera el monto del pago (${dto.Monto:N2}).");

            foreach (var imp in imputaciones.GroupBy(i => i.VentaId).Select(g => new { VentaId = g.Key, Monto = g.Sum(x => x.Monto) }))
            {
                await using var cmdLockV = new NpgsqlCommand("""
                    SELECT cliente_id, estado, saldo_pendiente_cc
                    FROM ventas
                    WHERE id = @vid
                    FOR UPDATE;
                    """, conn, tx);
                cmdLockV.Parameters.AddWithValue("vid", imp.VentaId);
                await using var rv = await cmdLockV.ExecuteReaderAsync();
                if (!await rv.ReadAsync())
                    throw new InvalidOperationException($"No existe la venta #{imp.VentaId} para imputar.");
                var vCliId = rv.IsDBNull(0) ? (long?)null : rv.GetInt64(0);
                var vEstado = rv.GetString(1);
                var vSaldo = rv.GetDecimal(2);
                await rv.DisposeAsync();

                if (vCliId != dto.ClienteId)
                    throw new InvalidOperationException($"La venta #{imp.VentaId} no pertenece al cliente #{dto.ClienteId}.");
                if (!string.Equals(vEstado, "COMPLETADA", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"La venta #{imp.VentaId} no está completada y no puede imputarse.");
                if (imp.Monto > vSaldo)
                    throw new InvalidOperationException($"El monto imputado (${imp.Monto:N2}) supera el saldo pendiente de la venta #{imp.VentaId} (${vSaldo:N2}).");

                await using (var cmdUpdV = new NpgsqlCommand("""
                    UPDATE ventas SET saldo_pendiente_cc = saldo_pendiente_cc - @m WHERE id = @vid;
                    """, conn, tx))
                {
                    cmdUpdV.Parameters.AddWithValue("m", imp.Monto);
                    cmdUpdV.Parameters.AddWithValue("vid", imp.VentaId);
                    await cmdUpdV.ExecuteNonQueryAsync();
                }

                await using var cmdImp = new NpgsqlCommand("""
                    INSERT INTO cliente_imputaciones (cliente_id, movimiento_pago_id, venta_id, monto_imputado)
                    VALUES (@cid, @mid, @vid, @m);
                    """, conn, tx);
                cmdImp.Parameters.AddWithValue("cid", dto.ClienteId);
                cmdImp.Parameters.AddWithValue("mid", movId);
                cmdImp.Parameters.AddWithValue("vid", imp.VentaId);
                cmdImp.Parameters.AddWithValue("m", imp.Monto);
                await cmdImp.ExecuteNonQueryAsync();
            }
        }
        else
        {
            // FIFO automático a las ventas fiadas más antiguas con saldo pendiente
            var pendientes = new List<(long VentaId, decimal Saldo)>();
            await using (var cmdPend = new NpgsqlCommand("""
                SELECT id, saldo_pendiente_cc
                FROM ventas
                WHERE cliente_id = @cid AND estado = 'COMPLETADA' AND saldo_pendiente_cc > 0
                ORDER BY creado_en ASC, id ASC
                FOR UPDATE;
                """, conn, tx))
            {
                cmdPend.Parameters.AddWithValue("cid", dto.ClienteId);
                await using var rp = await cmdPend.ExecuteReaderAsync();
                while (await rp.ReadAsync())
                    pendientes.Add((rp.GetInt64(0), rp.GetDecimal(1)));
            }

            var restante = dto.Monto;
            foreach (var (vid, saldo) in pendientes)
            {
                if (restante <= 0m) break;
                var aplicar = Math.Min(restante, saldo);
                await using (var cmdUpdV = new NpgsqlCommand(
                    "UPDATE ventas SET saldo_pendiente_cc = saldo_pendiente_cc - @m WHERE id = @vid;", conn, tx))
                {
                    cmdUpdV.Parameters.AddWithValue("m", aplicar);
                    cmdUpdV.Parameters.AddWithValue("vid", vid);
                    await cmdUpdV.ExecuteNonQueryAsync();
                }

                await using (var cmdImp = new NpgsqlCommand("""
                    INSERT INTO cliente_imputaciones (cliente_id, movimiento_pago_id, venta_id, monto_imputado)
                    VALUES (@cid, @mid, @vid, @m);
                    """, conn, tx))
                {
                    cmdImp.Parameters.AddWithValue("cid", dto.ClienteId);
                    cmdImp.Parameters.AddWithValue("mid", movId);
                    cmdImp.Parameters.AddWithValue("vid", vid);
                    cmdImp.Parameters.AddWithValue("m", aplicar);
                    await cmdImp.ExecuteNonQueryAsync();
                }

                restante -= aplicar;
            }
        }

        await tx.CommitAsync();
        return new MovimientoClienteResultadoDto(movId, dto.ClienteId, saldoAnterior, saldoPosterior);
    }

    public async Task<MovimientoClienteResultadoDto> AjustarSaldoAsync(
        long clienteId, long usuarioId, string tipo, decimal monto, string descripcion)
    {
        var tipoNorm = tipo.Trim().ToUpperInvariant();
        if (tipoNorm != "AJUSTE_DEBITO" && tipoNorm != "AJUSTE_CREDITO")
            throw new InvalidOperationException("Tipo inválido. Usá AJUSTE_DEBITO (aumenta deuda) o AJUSTE_CREDITO (descuenta deuda).");

        var desc = descripcion.Trim();
        if (desc.Length > 250) desc = desc[..250];

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        decimal saldoAnterior;
        const string sqlLock = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
        await using (var cmdLock = new NpgsqlCommand(sqlLock, conn, tx))
        {
            cmdLock.Parameters.AddWithValue("id", clienteId);
            var obj = await cmdLock.ExecuteScalarAsync();
            if (obj is null)
                throw new InvalidOperationException($"No existe el cliente #{clienteId}.");
            saldoAnterior = Convert.ToDecimal(obj);
        }

        decimal saldoPosterior;
        if (tipoNorm == "AJUSTE_DEBITO")
        {
            saldoPosterior = saldoAnterior + monto;
        }
        else
        {
            if (monto > saldoAnterior)
                throw new InvalidOperationException($"El ajuste de crédito (${monto:N2}) supera el saldo actual (${saldoAnterior:N2}).");
            saldoPosterior = saldoAnterior - monto;
        }

        const string sqlUpd = """
            UPDATE clientes
            SET saldo_actual = @saldo,
                actualizado_en = now()
            WHERE id = @id;
            """;
        await using (var cmdUpd = new NpgsqlCommand(sqlUpd, conn, tx))
        {
            cmdUpd.Parameters.AddWithValue("saldo", saldoPosterior);
            cmdUpd.Parameters.AddWithValue("id", clienteId);
            await cmdUpd.ExecuteNonQueryAsync();
        }

        const string sqlIns = """
            INSERT INTO movimientos_cuenta_corriente
                (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
            VALUES
                (@cliente_id, NULL, NULL, @usuario_id, NULL, @tipo, @monto, @saldo_anterior, @saldo_posterior, @descripcion)
            RETURNING id;
            """;
        long movId;
        await using (var cmdIns = new NpgsqlCommand(sqlIns, conn, tx))
        {
            cmdIns.Parameters.AddWithValue("cliente_id", clienteId);
            cmdIns.Parameters.AddWithValue("usuario_id", usuarioId);
            cmdIns.Parameters.AddWithValue("tipo", tipoNorm);
            cmdIns.Parameters.AddWithValue("monto", monto);
            cmdIns.Parameters.AddWithValue("saldo_anterior", saldoAnterior);
            cmdIns.Parameters.AddWithValue("saldo_posterior", saldoPosterior);
            cmdIns.Parameters.AddWithValue("descripcion", desc);
            movId = Convert.ToInt64(await cmdIns.ExecuteScalarAsync());
        }

        await tx.CommitAsync();
        return new MovimientoClienteResultadoDto(movId, clienteId, saldoAnterior, saldoPosterior);
    }

    public async Task<ResumenCuentaCorrienteDto> ObtenerResumenAsync()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT
                COUNT(*) FILTER (WHERE activo = true),
                COUNT(*) FILTER (WHERE saldo_actual > 0),
                COALESCE(SUM(CASE WHEN saldo_actual > 0 THEN saldo_actual ELSE 0 END), 0)
            FROM clientes;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return new ResumenCuentaCorrienteDto(0, 0, 0m);

        return new ResumenCuentaCorrienteDto(
            r.GetInt32(0),
            r.GetInt32(1),
            r.GetDecimal(2)
        );
    }

    private static object NormalizarOpcional(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? DBNull.Value : valor.Trim();
}
