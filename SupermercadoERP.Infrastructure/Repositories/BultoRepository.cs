using Npgsql;
using SupermercadoERP.Application.Bultos;

namespace SupermercadoERP.Infrastructure.Repositories;

public class BultoRepository : IBultoRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public BultoRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<List<BultoDto>> ListarActivosAsync()
    {
        var lista = new List<BultoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT b.id, b.producto_id, p.descripcion, p.codigo_barras,
                   b.codigo_bulto, b.nombre_bulto, b.unidades_por_bulto,
                   p.precio_venta, b.activo
            FROM producto_bultos b
            INNER JOIN productos p ON p.id = b.producto_id
            WHERE b.activo = TRUE
            ORDER BY p.descripcion, b.unidades_por_bulto;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new BultoDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                r.GetBoolean(8)
            ));
        }

        return lista;
    }

    public async Task<BultoDto?> BuscarPorCodigoAsync(string codigo)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            SELECT b.id, b.producto_id, p.descripcion, p.codigo_barras,
                   b.codigo_bulto, b.nombre_bulto, b.unidades_por_bulto,
                   p.precio_venta, b.activo
            FROM producto_bultos b
            INNER JOIN productos p ON p.id = b.producto_id
            WHERE b.activo = TRUE AND LOWER(b.codigo_bulto) = LOWER(@codigo)
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("codigo", codigo.Trim());
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        return new BultoDto(
            r.GetInt64(0),
            r.GetInt64(1),
            r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetDecimal(6),
            r.GetDecimal(7),
            r.GetBoolean(8)
        );
    }

    public async Task<long> CrearAsync(CrearBultoDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        const string sql = """
            INSERT INTO producto_bultos (producto_id, codigo_bulto, nombre_bulto, unidades_por_bulto, activo)
            VALUES (@producto_id, @codigo_bulto, @nombre_bulto, @unidades, TRUE)
            RETURNING id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("producto_id", dto.ProductoId);
        cmd.Parameters.AddWithValue("codigo_bulto", dto.CodigoBulto.Trim());
        cmd.Parameters.AddWithValue("nombre_bulto", dto.NombreBulto.Trim());
        cmd.Parameters.AddWithValue("unidades", dto.UnidadesPorBulto);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> DesactivarAsync(long id)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = "UPDATE producto_bultos SET activo = FALSE WHERE id = @id;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
