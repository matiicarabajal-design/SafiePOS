using Npgsql;
using SupermercadoERP.Application.Productos;

namespace SupermercadoERP.Infrastructure.Repositories;

public class CodigoAlternativoRepository : ICodigoAlternativoRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public CodigoAlternativoRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<List<CodigoAlternativoDto>> ListarPorProductoAsync(long productoId)
    {
        var lista = new List<CodigoAlternativoDto>();
        await using var conn = await _dataSource.OpenConnectionAsync();
        const string sql = """
            SELECT id, producto_id, codigo_barras, descripcion_presentacion
            FROM public.producto_codigos_alternativos
            WHERE producto_id = @pid
            ORDER BY id DESC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("pid", productoId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            lista.Add(new CodigoAlternativoDto(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3)
            ));
        }

        return lista;
    }

    public async Task<long> AgregarAsync(long productoId, CrearCodigoAlternativoDto dto)
    {
        var cod = dto.CodigoBarras.Trim();
        await using var conn = await _dataSource.OpenConnectionAsync();

        // Evitar colisión con códigos principales de otros productos
        await using (var cmdChk = new NpgsqlCommand(
            "SELECT id FROM public.productos WHERE LOWER(codigo_barras) = LOWER(@c) AND id <> @pid LIMIT 1;", conn))
        {
            cmdChk.Parameters.AddWithValue("c", cod);
            cmdChk.Parameters.AddWithValue("pid", productoId);
            if (await cmdChk.ExecuteScalarAsync() is not null)
                throw new InvalidOperationException($"El código '{cod}' ya pertenece como código principal a otro producto.");
        }

        const string sql = """
            INSERT INTO public.producto_codigos_alternativos (producto_id, codigo_barras, descripcion_presentacion)
            VALUES (@pid, @cod, @desc)
            RETURNING id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("pid", productoId);
        cmd.Parameters.AddWithValue("cod", cod);
        cmd.Parameters.AddWithValue("desc", string.IsNullOrWhiteSpace(dto.DescripcionPresentacion) ? DBNull.Value : dto.DescripcionPresentacion.Trim());
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> EliminarAsync(long codigoId)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM public.producto_codigos_alternativos WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", codigoId);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }
}
