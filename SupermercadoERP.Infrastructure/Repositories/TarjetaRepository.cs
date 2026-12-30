using Npgsql;
using SupermercadoERP.Application.Tarjetas;

namespace SupermercadoERP.Infrastructure.Repositories;

public class TarjetaRepository : ITarjetaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public TarjetaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<List<TarjetaSubmedioDto>> ListarAsync(bool incluirInactivas)
    {
        var lista = new List<TarjetaSubmedioDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT t.id, t.medio_pago_id, mp.nombre, t.nombre,
                   t.descuento_porcentaje, t.dias_vigencia, t.activa
            FROM tarjetas_submedios t
            INNER JOIN medios_pago mp ON mp.id = t.medio_pago_id
            WHERE (@mostrarInactivas OR t.activa = TRUE)
            ORDER BY mp.id, t.nombre;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("mostrarInactivas", incluirInactivas);

        var hoy = DateTime.Now;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var dias = r.GetString(5);
            var activa = r.GetBoolean(6);
            lista.Add(new TarjetaSubmedioDto(
                r.GetInt64(0),
                r.GetInt16(1),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4),
                dias,
                activa && TarjetaRules.AplicaEnFecha(dias, hoy),
                activa
            ));
        }

        return lista;
    }

    public async Task<long> CrearAsync(GuardarTarjetaDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            INSERT INTO tarjetas_submedios (medio_pago_id, nombre, descuento_porcentaje, dias_vigencia, activa)
            VALUES (@medio_pago_id, @nombre, @descuento, @dias, @activa)
            RETURNING id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("medio_pago_id", dto.MedioPagoId);
        cmd.Parameters.AddWithValue("nombre", dto.Nombre.Trim());
        cmd.Parameters.AddWithValue("descuento", dto.DescuentoPorcentaje);
        cmd.Parameters.AddWithValue("dias", string.IsNullOrWhiteSpace(dto.DiasVigencia) ? "TODOS" : dto.DiasVigencia.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("activa", dto.Activa);

        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> ActualizarAsync(long id, GuardarTarjetaDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            UPDATE tarjetas_submedios
            SET medio_pago_id = @medio_pago_id,
                nombre = @nombre,
                descuento_porcentaje = @descuento,
                dias_vigencia = @dias,
                activa = @activa
            WHERE id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("medio_pago_id", dto.MedioPagoId);
        cmd.Parameters.AddWithValue("nombre", dto.Nombre.Trim());
        cmd.Parameters.AddWithValue("descuento", dto.DescuentoPorcentaje);
        cmd.Parameters.AddWithValue("dias", string.IsNullOrWhiteSpace(dto.DiasVigencia) ? "TODOS" : dto.DiasVigencia.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("activa", dto.Activa);

        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> DesactivarAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = "UPDATE tarjetas_submedios SET activa = FALSE WHERE id = @id;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<List<ResumenTarjetaDto>> ObtenerResumenAsync(DateOnly desde, DateOnly hasta)
    {
        var lista = new List<ResumenTarjetaDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT pg.medio_pago_id,
                   mp.nombre AS medio_pago_nombre,
                   pg.tarjeta_id,
                   COALESCE(t.nombre, 'Sin especificar') AS tarjeta_nombre,
                   COUNT(*)::int AS cantidad_operaciones,
                   COALESCE(SUM(pg.monto), 0) AS monto_total
            FROM pagos pg
            INNER JOIN ventas v ON v.id = pg.venta_id
            INNER JOIN medios_pago mp ON mp.id = pg.medio_pago_id
            LEFT JOIN tarjetas_submedios t ON t.id = pg.tarjeta_id
            WHERE v.estado <> 'ANULADA'
              AND v.creado_en::date >= @desde
              AND v.creado_en::date <= @hasta
            GROUP BY pg.medio_pago_id, mp.nombre, pg.tarjeta_id, t.nombre
            ORDER BY mp.id, monto_total DESC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("desde", desde.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("hasta", hasta.ToDateTime(TimeOnly.MinValue));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new ResumenTarjetaDto(
                r.GetInt16(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetInt64(2),
                r.GetString(3),
                r.GetInt32(4),
                r.GetDecimal(5)
            ));
        }

        return lista;
    }
}
