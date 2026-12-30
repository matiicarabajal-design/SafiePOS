using Npgsql;
using SupermercadoERP.Application.Configuracion;

namespace SupermercadoERP.Infrastructure.Repositories;

public class ConfiguracionOperativaRepository : IConfiguracionOperativaRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public ConfiguracionOperativaRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<ConfiguracionOperativaDto> ObtenerAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT permitir_venta_sin_stock, arqueo_ciego_cajero,
                   tope_consumidor_final_sin_dni, facturar_automatico_al_cobrar,
                   backup_carpeta_externa
            FROM public.configuracion_operativa
            WHERE id = 1;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return new ConfiguracionOperativaDto(true, true, 344488m, false, null);

        return new ConfiguracionOperativaDto(
            r.GetBoolean(0),
            r.GetBoolean(1),
            r.GetDecimal(2),
            r.GetBoolean(3),
            r.IsDBNull(4) ? null : r.GetString(4)
        );
    }

    public async Task GuardarAsync(ConfiguracionOperativaDto dto)
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.configuracion_operativa
                (id, permitir_venta_sin_stock, arqueo_ciego_cajero, tope_consumidor_final_sin_dni, facturar_automatico_al_cobrar, backup_carpeta_externa, actualizado_en)
            VALUES (1, @sin_stock, @ciego, @tope, @auto_fact, @ext, NOW())
            ON CONFLICT (id) DO UPDATE SET
                permitir_venta_sin_stock = EXCLUDED.permitir_venta_sin_stock,
                arqueo_ciego_cajero = EXCLUDED.arqueo_ciego_cajero,
                tope_consumidor_final_sin_dni = EXCLUDED.tope_consumidor_final_sin_dni,
                facturar_automatico_al_cobrar = EXCLUDED.facturar_automatico_al_cobrar,
                backup_carpeta_externa = EXCLUDED.backup_carpeta_externa,
                actualizado_en = NOW();
            """, conn);

        cmd.Parameters.AddWithValue("sin_stock", dto.PermitirVentaSinStock);
        cmd.Parameters.AddWithValue("ciego", dto.ArqueoCiegoCajero);
        cmd.Parameters.AddWithValue("tope", Math.Max(0m, dto.TopeConsumidorFinalSinDni));
        cmd.Parameters.AddWithValue("auto_fact", dto.FacturarAutomaticoAlCobrar);
        cmd.Parameters.AddWithValue("ext", string.IsNullOrWhiteSpace(dto.BackupCarpetaExterna) ? DBNull.Value : dto.BackupCarpetaExterna.Trim());
        await cmd.ExecuteNonQueryAsync();
    }
}
