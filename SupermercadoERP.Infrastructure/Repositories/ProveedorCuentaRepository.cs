using Npgsql;
using NpgsqlTypes;
using SupermercadoERP.Application.Proveedores;

namespace SupermercadoERP.Infrastructure.Repositories;

public class ProveedorCuentaRepository : IProveedorCuentaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public ProveedorCuentaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<CuentaProveedorResumenDto?> ObtenerCuentaAsync(long proveedorId, int limite = 50)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        string razonSocial;
        decimal saldoActual;
        await using (var cmdP = new NpgsqlCommand(
            "SELECT razon_social, COALESCE(saldo_actual, 0) FROM public.proveedores WHERE id = @id;", conn))
        {
            cmdP.Parameters.AddWithValue("id", proveedorId);
            await using var rp = await cmdP.ExecuteReaderAsync();
            if (!await rp.ReadAsync()) return null;
            razonSocial = rp.GetString(0);
            saldoActual = rp.GetDecimal(1);
        }

        var movs = new List<MovimientoProveedorDto>();
        const string sqlMov = """
            SELECT m.id, m.proveedor_id, m.compra_id, u.username, m.medio_pago, m.tipo,
                   m.monto, m.saldo_anterior, m.saldo_posterior, m.comprobante, m.observaciones, m.creado_en
            FROM public.movimientos_proveedor m
            INNER JOIN public.usuarios u ON u.id = m.usuario_id
            WHERE m.proveedor_id = @pid
            ORDER BY m.id DESC
            LIMIT @lim;
            """;

        await using (var cmdM = new NpgsqlCommand(sqlMov, conn))
        {
            cmdM.Parameters.AddWithValue("pid", proveedorId);
            cmdM.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 200));
            await using var r = await cmdM.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                movs.Add(new MovimientoProveedorDto(
                    r.GetInt64(0),
                    r.GetInt64(1),
                    r.IsDBNull(2) ? null : r.GetInt64(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetDecimal(6),
                    r.GetDecimal(7),
                    r.GetDecimal(8),
                    r.IsDBNull(9) ? null : r.GetString(9),
                    r.IsDBNull(10) ? null : r.GetString(10),
                    r.GetFieldValue<DateTimeOffset>(11)
                ));
            }
        }

        return new CuentaProveedorResumenDto(proveedorId, razonSocial, saldoActual, movs);
    }

    public async Task<decimal> RegistrarPagoAsync(long proveedorId, long usuarioId, RegistrarPagoProveedorDto dto)
    {
        if (dto.Monto <= 0m)
            throw new InvalidOperationException("El monto del pago debe ser mayor a cero.");

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        decimal saldoAnterior;
        await using (var cmdP = new NpgsqlCommand(
            "SELECT COALESCE(saldo_actual, 0) FROM public.proveedores WHERE id = @id FOR UPDATE;", conn, tx))
        {
            cmdP.Parameters.AddWithValue("id", proveedorId);
            var obj = await cmdP.ExecuteScalarAsync();
            if (obj is null)
                throw new KeyNotFoundException($"No existe el proveedor #{proveedorId}.");
            saldoAnterior = Convert.ToDecimal(obj);
        }

        var saldoPosterior = Math.Max(0m, saldoAnterior - dto.Monto);

        await using (var cmdUpd = new NpgsqlCommand(
            "UPDATE public.proveedores SET saldo_actual = @s WHERE id = @id;", conn, tx))
        {
            cmdUpd.Parameters.AddWithValue("s", saldoPosterior);
            cmdUpd.Parameters.AddWithValue("id", proveedorId);
            await cmdUpd.ExecuteNonQueryAsync();
        }

        // Si indicó una compra puntual, imputar el pago en la factura
        if (dto.CompraId.HasValue && dto.CompraId.Value > 0)
        {
            await using var cmdComp = new NpgsqlCommand("""
                UPDATE public.compras
                SET monto_pagado = LEAST(total, monto_pagado + @m),
                    pagada = (monto_pagado + @m) >= total
                WHERE id = @cid AND proveedor_id = @pid;
                """, conn, tx);
            cmdComp.Parameters.AddWithValue("m", dto.Monto);
            cmdComp.Parameters.AddWithValue("cid", dto.CompraId.Value);
            cmdComp.Parameters.AddWithValue("pid", proveedorId);
            await cmdComp.ExecuteNonQueryAsync();
        }

        const string sqlMov = """
            INSERT INTO public.movimientos_proveedor
                (proveedor_id, compra_id, usuario_id, medio_pago, tipo, monto, saldo_anterior, saldo_posterior, comprobante, observaciones)
            VALUES
                (@pid, @cid, @uid, @mp, 'PAGO', @monto, @sa, @sp, @comp, @obs);
            """;

        await using (var cmdMov = new NpgsqlCommand(sqlMov, conn, tx))
        {
            cmdMov.Parameters.AddWithValue("pid", proveedorId);
            cmdMov.Parameters.Add("cid", NpgsqlDbType.Bigint).Value = (object?)dto.CompraId ?? DBNull.Value;
            cmdMov.Parameters.AddWithValue("uid", usuarioId);
            cmdMov.Parameters.AddWithValue("mp", string.IsNullOrWhiteSpace(dto.MedioPago) ? "EFECTIVO" : dto.MedioPago.Trim().ToUpperInvariant());
            cmdMov.Parameters.AddWithValue("monto", dto.Monto);
            cmdMov.Parameters.AddWithValue("sa", saldoAnterior);
            cmdMov.Parameters.AddWithValue("sp", saldoPosterior);
            cmdMov.Parameters.AddWithValue("comp", string.IsNullOrWhiteSpace(dto.Comprobante) ? DBNull.Value : dto.Comprobante.Trim());
            cmdMov.Parameters.AddWithValue("obs", string.IsNullOrWhiteSpace(dto.Observaciones) ? DBNull.Value : dto.Observaciones.Trim());
            await cmdMov.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return saldoPosterior;
    }

    public async Task<List<CompraVencimientoDto>> ObtenerVencimientosPendientesAsync()
    {
        var lista = new List<CompraVencimientoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT c.id, c.proveedor_id, p.razon_social, c.numero_comprobante,
                   c.total, c.monto_pagado, GREATEST(c.total - c.monto_pagado, 0) AS pendiente,
                   c.fecha_vencimiento
            FROM public.compras c
            INNER JOIN public.proveedores p ON p.id = c.proveedor_id
            WHERE c.pagada = FALSE
            ORDER BY c.fecha_vencimiento ASC NULLS LAST, c.id DESC
            LIMIT 100;
            """;

        var hoy = DateOnly.FromDateTime(DateTime.Today);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            DateOnly? vto = r.IsDBNull(7) ? null : DateOnly.FromDateTime(r.GetDateTime(7));
            lista.Add(new CompraVencimientoDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                vto,
                vto.HasValue && vto.Value < hoy
            ));
        }

        return lista;
    }
}
