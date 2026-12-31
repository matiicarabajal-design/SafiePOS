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

    public async Task<EstadoProduccionDbDto> ObtenerEstadoProduccionDbAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();

        string pgVersion;
        await using (var cmd = new NpgsqlCommand("SELECT version();", conn))
            pgVersion = (await cmd.ExecuteScalarAsync())?.ToString() ?? "desconocida";

        string? ultimaMigracion = null;
        await using (var cmd = new NpgsqlCommand("""
            SELECT version FROM public.schema_migrations ORDER BY version DESC LIMIT 1;
            """, conn))
        {
            ultimaMigracion = await cmd.ExecuteScalarAsync() as string;
        }

        int adminsPend = 0, supActivos = 0, supSinPin = 0, adminsPin = 0;
        await using (var cmd = new NpgsqlCommand("""
            SELECT
                COUNT(*) FILTER (WHERE UPPER(r.nombre) = 'ADMIN' AND u.activo = TRUE AND COALESCE(u.debe_cambiar_password, FALSE) = TRUE),
                COUNT(*) FILTER (WHERE UPPER(r.nombre) = 'SUPERVISOR' AND u.activo = TRUE),
                COUNT(*) FILTER (WHERE UPPER(r.nombre) = 'SUPERVISOR' AND u.activo = TRUE AND (u.pin_supervisor_hash IS NULL OR u.pin_supervisor_hash = '')),
                COUNT(*) FILTER (WHERE UPPER(r.nombre) = 'ADMIN' AND u.activo = TRUE AND u.pin_supervisor_hash IS NOT NULL AND u.pin_supervisor_hash <> '')
            FROM public.usuarios u
            INNER JOIN public.roles r ON r.id = u.rol_id;
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            if (await r.ReadAsync())
            {
                adminsPend = r.GetInt32(0);
                supActivos = r.GetInt32(1);
                supSinPin = r.GetInt32(2);
                adminsPin = r.GetInt32(3);
            }
        }

        long prodActivos;
        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.productos WHERE activo = TRUE;", conn))
            prodActivos = Convert.ToInt64(await cmd.ExecuteScalarAsync());

        string fiscalRs = "", fiscalCuit = "", fiscalModo = "SIMULADO";
        int fiscalPv = 1;
        string? fiscalPfx = null, fiscalPfxPwd = null;
        await using (var cmd = new NpgsqlCommand("""
            SELECT razon_social, cuit, modo_afip, punto_venta, certificado_pfx_path, certificado_password
            FROM public.configuracion_fiscal WHERE id = 1;
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            if (await r.ReadAsync())
            {
                fiscalRs = r.GetString(0);
                fiscalCuit = r.GetString(1);
                fiscalModo = r.GetString(2);
                fiscalPv = r.GetInt32(3);
                fiscalPfx = r.IsDBNull(4) ? null : r.GetString(4);
                fiscalPfxPwd = r.IsDBNull(5) ? null : r.GetString(5);
            }
        }

        string? backupExt = null;
        string politicaFiado = "ELEGIBLE";
        decimal topeSinDni = 344488m;
        await using (var cmd = new NpgsqlCommand("""
            SELECT backup_carpeta_externa, politica_anulacion_fiado_pagado, tope_consumidor_final_sin_dni
            FROM public.configuracion_operativa WHERE id = 1;
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            if (await r.ReadAsync())
            {
                backupExt = r.IsDBNull(0) ? null : r.GetString(0);
                politicaFiado = r.GetString(1);
                topeSinDni = r.GetDecimal(2);
            }
        }

        return new EstadoProduccionDbDto(
            pgVersion,
            ultimaMigracion,
            adminsPend,
            supActivos,
            supSinPin,
            adminsPin,
            prodActivos,
            fiscalRs,
            fiscalCuit,
            fiscalModo,
            fiscalPv,
            fiscalPfx,
            fiscalPfxPwd,
            backupExt,
            politicaFiado,
            topeSinDni
        );
    }
}
