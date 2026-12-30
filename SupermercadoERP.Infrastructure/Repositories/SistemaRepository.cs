using Npgsql;
using SupermercadoERP.Application.Mantenimiento;

namespace SupermercadoERP.Infrastructure.Repositories;

public class SistemaRepository : ISistemaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public SistemaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<int> PingAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT 1;", conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task<DiagnosticoDbDto> ObtenerDiagnosticoDbAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        string pgVersion;
        long totalVentas;
        long totalProductos;

        await using (var cmd = new NpgsqlCommand("SELECT version();", conn))
            pgVersion = (await cmd.ExecuteScalarAsync())?.ToString() ?? "desconocida";

        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.ventas;", conn))
            totalVentas = Convert.ToInt64(await cmd.ExecuteScalarAsync());

        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.productos;", conn))
            totalProductos = Convert.ToInt64(await cmd.ExecuteScalarAsync());

        return new DiagnosticoDbDto(pgVersion, totalVentas, totalProductos);
    }
}
