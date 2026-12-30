using Npgsql;
using SupermercadoERP.Application.Gastos;

namespace SupermercadoERP.Infrastructure.Repositories;

public class GastoRepository : IGastoRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public GastoRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<List<GastoOperativoDto>> ListarAsync(DateOnly desde, DateOnly hasta)
    {
        var lista = new List<GastoOperativoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            SELECT g.id, g.fecha, g.categoria, g.descripcion, g.monto, g.medio_pago, u.username, g.creado_en
            FROM public.gastos_operativos g
            INNER JOIN public.usuarios u ON u.id = g.usuario_id
            WHERE g.fecha >= @desde AND g.fecha <= @hasta
            ORDER BY g.fecha DESC, g.id DESC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("desde", desde.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("hasta", hasta.ToDateTime(TimeOnly.MinValue));

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new GastoOperativoDto(
                r.GetInt64(0),
                DateOnly.FromDateTime(r.GetDateTime(1)),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4),
                r.GetString(5),
                r.GetString(6),
                r.GetFieldValue<DateTimeOffset>(7)
            ));
        }

        return lista;
    }

    public async Task<long> CrearAsync(long usuarioId, CrearGastoOperativoDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            INSERT INTO public.gastos_operativos (fecha, categoria, descripcion, monto, medio_pago, usuario_id)
            VALUES (@fecha, @cat, @desc, @monto, @mp, @uid)
            RETURNING id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("fecha", dto.Fecha.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("cat", string.IsNullOrWhiteSpace(dto.Categoria) ? "OTROS" : dto.Categoria.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("desc", dto.Descripcion.Trim());
        cmd.Parameters.AddWithValue("monto", dto.Monto);
        cmd.Parameters.AddWithValue("mp", string.IsNullOrWhiteSpace(dto.MedioPago) ? "EFECTIVO" : dto.MedioPago.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("uid", usuarioId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> EliminarAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM public.gastos_operativos WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<ResultadoNetoDto> ObtenerResultadoNetoAsync(DateOnly desde, DateOnly hasta)
    {
        var desdeDt = desde.ToDateTime(TimeOnly.MinValue);
        var hastaExcl = hasta.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using var conn = await _dataSource.OpenConnectionAsync();

        decimal ventasTotales = 0m;
        decimal costoMercaderia = 0m;

        const string sqlVentas = """
            SELECT COALESCE(SUM(vd.subtotal), 0), COALESCE(SUM(vd.cantidad * vd.costo_unitario), 0)
            FROM public.venta_detalles vd
            INNER JOIN public.ventas v ON v.id = vd.venta_id
            WHERE v.anulada_por IS NULL
              AND v.creado_en >= @desde
              AND v.creado_en < @hasta;
            """;

        await using (var cmdV = new NpgsqlCommand(sqlVentas, conn))
        {
            cmdV.Parameters.AddWithValue("desde", desdeDt);
            cmdV.Parameters.AddWithValue("hasta", hastaExcl);
            await using var rv = await cmdV.ExecuteReaderAsync();
            if (await rv.ReadAsync())
            {
                ventasTotales = rv.GetDecimal(0);
                costoMercaderia = rv.GetDecimal(1);
            }
        }

        var porCategoria = new List<GastoPorCategoriaDto>();
        const string sqlGastos = """
            SELECT categoria, COALESCE(SUM(monto), 0)
            FROM public.gastos_operativos
            WHERE fecha >= @desde AND fecha <= @hasta
            GROUP BY categoria
            ORDER BY SUM(monto) DESC;
            """;

        await using (var cmdG = new NpgsqlCommand(sqlGastos, conn))
        {
            cmdG.Parameters.AddWithValue("desde", desdeDt);
            cmdG.Parameters.AddWithValue("hasta", hasta.ToDateTime(TimeOnly.MinValue));
            await using var rg = await cmdG.ExecuteReaderAsync();
            while (await rg.ReadAsync())
                porCategoria.Add(new GastoPorCategoriaDto(rg.GetString(0), rg.GetDecimal(1)));
        }

        var gananciaBruta = ventasTotales - costoMercaderia;
        var gastosOperativos = porCategoria.Sum(x => x.Total);
        var resultadoNeto = gananciaBruta - gastosOperativos;
        var margenNeto = ventasTotales > 0m
            ? Math.Round((resultadoNeto / ventasTotales) * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;

        return new ResultadoNetoDto(
            desde, hasta, ventasTotales, costoMercaderia, gananciaBruta,
            gastosOperativos, resultadoNeto, margenNeto, porCategoria);
    }
}
