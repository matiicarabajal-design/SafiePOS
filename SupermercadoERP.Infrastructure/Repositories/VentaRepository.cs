using Npgsql;
using NpgsqlTypes;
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

    public async Task<List<VentaResumenDto>> ObtenerRecientesAsync(int limite = 50)
    {
        var lista = new List<VentaResumenDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        const string sql = """
            SELECT id, sucursal_id, caja_id, usuario_id, subtotal, descuento, total, estado, creado_en
            FROM ventas
            ORDER BY id DESC
            LIMIT @limite;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("limite", Math.Clamp(limite, 1, 200));

        await using var reader = await cmd.ExecuteReaderAsync();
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
                reader.GetFieldValue<DateTimeOffset>(8)
            ));
        }

        return lista;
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

    public async Task<bool> AnularVentaAsync(long id, long usuarioId, string? motivo = null)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long sucursalId;
        long? clienteId;
        const string sqlVenta = """
            SELECT sucursal_id, cliente_id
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
            clienteId = r.IsDBNull(1) ? null : r.GetInt64(1);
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

        // Si tuvo pago en Cuenta Corriente, revertir deuda en el cliente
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
                const string sqlCli = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
                decimal saldoAnterior;
                await using (var cmdCli = new NpgsqlCommand(sqlCli, conn, tx))
                {
                    cmdCli.Parameters.AddWithValue("id", clienteId.Value);
                    saldoAnterior = Convert.ToDecimal(await cmdCli.ExecuteScalarAsync());
                }

                var montoRev = Math.Min(montoFiado, saldoAnterior);
                if (montoRev > 0m)
                {
                    var saldoPosterior = saldoAnterior - montoRev;
                    const string sqlUpdCli = "UPDATE clientes SET saldo_actual = @s, actualizado_en = now() WHERE id = @id;";
                    await using (var cmdUpd = new NpgsqlCommand(sqlUpdCli, conn, tx))
                    {
                        cmdUpd.Parameters.AddWithValue("s", saldoPosterior);
                        cmdUpd.Parameters.AddWithValue("id", clienteId.Value);
                        await cmdUpd.ExecuteNonQueryAsync();
                    }

                    const string sqlMovCc = """
                        INSERT INTO movimientos_cuenta_corriente
                            (cliente_id, venta_id, caja_id, usuario_id, medio_pago_id, tipo, monto, saldo_anterior, saldo_posterior, descripcion)
                        VALUES
                            (@cliente_id, @venta_id, NULL, @usuario_id, @mp, 'REVERSION', @monto, @sa, @sp, @desc);
                        """;
                    await using var cmdCc = new NpgsqlCommand(sqlMovCc, conn, tx);
                    cmdCc.Parameters.AddWithValue("cliente_id", clienteId.Value);
                    cmdCc.Parameters.AddWithValue("venta_id", id);
                    cmdCc.Parameters.AddWithValue("usuario_id", usuarioId);
                    cmdCc.Parameters.AddWithValue("mp", MedioPagoCuentaCorriente);
                    cmdCc.Parameters.AddWithValue("monto", montoRev);
                    cmdCc.Parameters.AddWithValue("sa", saldoAnterior);
                    cmdCc.Parameters.AddWithValue("sp", saldoPosterior);
                    cmdCc.Parameters.AddWithValue("desc", motivoMov);
                    await cmdCc.ExecuteNonQueryAsync();
                }
            }
        }

        const string sqlAnular = """
            UPDATE ventas
            SET estado = 'ANULADA',
                anulada_por = @usuario_id,
                anulada_en = now(),
                motivo_anulacion = @motivo
            WHERE id = @id;
            """;

        await using var cmdAnular = new NpgsqlCommand(sqlAnular, conn, tx);
        cmdAnular.Parameters.AddWithValue("id", id);
        cmdAnular.Parameters.AddWithValue("usuario_id", usuarioId);
        cmdAnular.Parameters.Add(new NpgsqlParameter("motivo", NpgsqlDbType.Varchar)
        {
            Value = (object?)motivoLimpio ?? DBNull.Value
        });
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

        if (dto.CajaId.HasValue)
        {
            const string sqlCaja = "SELECT estado, sucursal_id FROM cajas WHERE id = @caja_id FOR SHARE;";
            await using var cmdCaja = new NpgsqlCommand(sqlCaja, conn, tx);
            cmdCaja.Parameters.AddWithValue("caja_id", dto.CajaId.Value);
            await using var rCaja = await cmdCaja.ExecuteReaderAsync();
            if (!await rCaja.ReadAsync())
                throw new InvalidOperationException("La caja indicada no existe.");
            var estadoCaja = rCaja.GetString(0);
            var cajaSucursalId = rCaja.GetInt64(1);
            if (!string.Equals(estadoCaja, "ABIERTA", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La caja indicada no está abierta.");
            if (cajaSucursalId != sucursalId)
                throw new InvalidOperationException("La caja indicada no pertenece a la sucursal de la venta.");
        }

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

        // Si el reintegro es en Cuenta Corriente, descontar de la deuda del cliente
        if (dto.MedioPagoId == MedioPagoCuentaCorriente)
        {
            if (!clienteId.HasValue)
                throw new InvalidOperationException("Solo podés reintegrar a Cuenta Corriente una venta asociada a un cliente.");

            if (totalDevolucion > 0m)
            {
                decimal saldoAnterior;
                const string sqlCli = "SELECT saldo_actual FROM clientes WHERE id = @id FOR UPDATE;";
                await using (var cmdCli = new NpgsqlCommand(sqlCli, conn, tx))
                {
                    cmdCli.Parameters.AddWithValue("id", clienteId.Value);
                    saldoAnterior = Convert.ToDecimal(await cmdCli.ExecuteScalarAsync());
                }

                if (saldoAnterior < totalDevolucion)
                {
                    throw new InvalidOperationException(
                        $"El saldo pendiente del cliente (${saldoAnterior:N2}) es menor al reintegro (${totalDevolucion:N2}). Elegí EFECTIVO u otro medio para devolver la diferencia.");
                }

                var saldoPosterior = saldoAnterior - totalDevolucion;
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
                cmdCc.Parameters.AddWithValue("monto", totalDevolucion);
                cmdCc.Parameters.AddWithValue("sa", saldoAnterior);
                cmdCc.Parameters.AddWithValue("sp", saldoPosterior);
                cmdCc.Parameters.AddWithValue("desc", descCc);
                await cmdCc.ExecuteNonQueryAsync();
            }
        }

        const string sqlInsertDev = """
            INSERT INTO devoluciones (venta_id, sucursal_id, caja_id, usuario_id, medio_pago_id, total_reintegrado, motivo)
            VALUES (@venta_id, @sucursal_id, @caja_id, @usuario_id, @medio_pago_id, @total_reintegrado, @motivo)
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
            cmdDev.Parameters.AddWithValue("medio_pago_id", dto.MedioPagoId);
            cmdDev.Parameters.AddWithValue("total_reintegrado", totalDevolucion);
            cmdDev.Parameters.AddWithValue("motivo", motivo);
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
        return new RegistrarDevolucionResultadoDto(devolucionId, dto.VentaId, totalDevolucion);
    }

    public async Task<List<DevolucionResumenDto>> ObtenerDevolucionesPorVentaAsync(long ventaId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var cabeceras = new List<(long Id, long VentaId, long? CajaId, string Usuario, string MedioPago, decimal Total, string Motivo, DateTimeOffset CreadoEn)>();
        const string sqlCab = """
            SELECT d.id, d.venta_id, d.caja_id, u.username, mp.nombre, d.total_reintegrado, d.motivo, d.creado_en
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
                    r.GetFieldValue<DateTimeOffset>(7)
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
                cab.Total, cab.Motivo, cab.CreadoEn, items
            ));
        }

        return resultado;
    }

    public async Task<RegistrarVentaResultadoDto> RegistrarVentaAsync(RegistrarVentaDto dto, Func<bool>? autorizarDescuentoAlto = null)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // 0. Idempotencia: si este UUID ya fue procesado, devolver la venta existente sin duplicar stock ni pagos
        const string sqlIdem = "SELECT id, subtotal, total, COALESCE(vuelto, 0) FROM ventas WHERE idempotency_key = @idempotency_key;";
        await using (var cmdIdem = new NpgsqlCommand(sqlIdem, conn, tx))
        {
            cmdIdem.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
            await using var rIdem = await cmdIdem.ExecuteReaderAsync();
            if (await rIdem.ReadAsync())
            {
                var resExistente = new RegistrarVentaResultadoDto(
                    rIdem.GetInt64(0),
                    rIdem.GetDecimal(1),
                    rIdem.GetDecimal(2),
                    rIdem.GetDecimal(3));
                await rIdem.CloseAsync();
                await tx.RollbackAsync();
                return resExistente;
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
            INSERT INTO ventas (sucursal_id, caja_id, usuario_id, idempotency_key, subtotal, descuento, total, cliente_id, monto_recibido, vuelto)
            VALUES (@sucursal_id, @caja_id, @usuario_id, @idempotency_key, @subtotal, @descuento, @total, @cliente_id, @monto_recibido, @vuelto)
            ON CONFLICT (idempotency_key) DO NOTHING
            RETURNING id;
            """;

        await using var cmdVenta = new NpgsqlCommand(sqlVenta, conn, tx);
        cmdVenta.Parameters.AddWithValue("sucursal_id", dto.SucursalId);
        cmdVenta.Parameters.AddWithValue("caja_id", dto.CajaId);
        cmdVenta.Parameters.AddWithValue("usuario_id", dto.UsuarioId);
        cmdVenta.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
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
            await using var cmdExisting = new NpgsqlCommand("SELECT id, subtotal, total, COALESCE(vuelto, 0) FROM ventas WHERE idempotency_key = @idempotency_key;", conn);
            cmdExisting.Parameters.AddWithValue("idempotency_key", dto.IdempotencyKey);
            await using var rExisting = await cmdExisting.ExecuteReaderAsync();
            await rExisting.ReadAsync();
            return new RegistrarVentaResultadoDto(rExisting.GetInt64(0), rExisting.GetDecimal(1), rExisting.GetDecimal(2), rExisting.GetDecimal(3));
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
}
