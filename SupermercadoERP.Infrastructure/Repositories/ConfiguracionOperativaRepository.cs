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

    private const string DefaultAccesosRapidos = "Panadería:Pan,Verdulería:Verdura,Bolsa:Bolsa,Hielo:Hielo,Carnicería:Carne,Bebidas:Bebida";

    public async Task<ConfiguracionOperativaDto> ObtenerAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT permitir_venta_sin_stock, arqueo_ciego_cajero,
                   tope_consumidor_final_sin_dni, facturar_automatico_al_cobrar,
                   backup_carpeta_externa, politica_anulacion_fiado_pagado,
                   admin_modo_cajero, accesos_rapidos_pos,
                   monitor_activa_segundos, monitor_parada_minutos, monitor_offline_segundos,
                   monitor_tope_efectivo
            FROM public.configuracion_operativa
            WHERE id = 1;
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return new ConfiguracionOperativaDto(true, true, 344488m, false, null, PoliticasAnulacionFiado.Elegible, false, DefaultAccesosRapidos, 30, 3, 45, 0m);

        return new ConfiguracionOperativaDto(
            r.GetBoolean(0),
            r.GetBoolean(1),
            r.GetDecimal(2),
            r.GetBoolean(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.IsDBNull(5) ? PoliticasAnulacionFiado.Elegible : r.GetString(5),
            !r.IsDBNull(6) && r.GetBoolean(6),
            r.IsDBNull(7) ? DefaultAccesosRapidos : r.GetString(7),
            r.IsDBNull(8) ? 30 : Math.Clamp(r.GetInt32(8), 10, 300),
            r.IsDBNull(9) ? 3 : Math.Clamp(r.GetInt32(9), 1, 60),
            r.IsDBNull(10) ? 45 : Math.Clamp(r.GetInt32(10), 15, 300),
            r.IsDBNull(11) ? 0m : Math.Max(0m, r.GetDecimal(11))
        );
    }

    public async Task GuardarAsync(ConfiguracionOperativaDto dto)
    {
        var politica = PoliticasAnulacionFiado.Normalizar(dto.PoliticaAnulacionFiadoPagado)
                       ?? throw new InvalidOperationException(
                           "Política de anulación de fiado inválida. Valores permitidos: ELEGIBLE, SALDO_A_FAVOR, DEVOLVER_EFECTIVO, SOLO_DEVOLUCIONES.");

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.configuracion_operativa
                (id, permitir_venta_sin_stock, arqueo_ciego_cajero, tope_consumidor_final_sin_dni,
                 facturar_automatico_al_cobrar, backup_carpeta_externa, politica_anulacion_fiado_pagado,
                 admin_modo_cajero, accesos_rapidos_pos,
                 monitor_activa_segundos, monitor_parada_minutos, monitor_offline_segundos,
                 monitor_tope_efectivo, actualizado_en)
            VALUES (1, @sin_stock, @ciego, @tope, @auto_fact, @ext, @politica, @admin_modo_cajero, @accesos_rapidos,
                    @mon_act, @mon_par, @mon_off, @mon_tope, NOW())
            ON CONFLICT (id) DO UPDATE SET
                permitir_venta_sin_stock = EXCLUDED.permitir_venta_sin_stock,
                arqueo_ciego_cajero = EXCLUDED.arqueo_ciego_cajero,
                tope_consumidor_final_sin_dni = EXCLUDED.tope_consumidor_final_sin_dni,
                facturar_automatico_al_cobrar = EXCLUDED.facturar_automatico_al_cobrar,
                backup_carpeta_externa = EXCLUDED.backup_carpeta_externa,
                politica_anulacion_fiado_pagado = EXCLUDED.politica_anulacion_fiado_pagado,
                admin_modo_cajero = EXCLUDED.admin_modo_cajero,
                accesos_rapidos_pos = EXCLUDED.accesos_rapidos_pos,
                monitor_activa_segundos = EXCLUDED.monitor_activa_segundos,
                monitor_parada_minutos = EXCLUDED.monitor_parada_minutos,
                monitor_offline_segundos = EXCLUDED.monitor_offline_segundos,
                monitor_tope_efectivo = EXCLUDED.monitor_tope_efectivo,
                actualizado_en = NOW();
            """, conn);

        cmd.Parameters.AddWithValue("sin_stock", dto.PermitirVentaSinStock);
        cmd.Parameters.AddWithValue("ciego", dto.ArqueoCiegoCajero);
        cmd.Parameters.AddWithValue("tope", Math.Max(0m, dto.TopeConsumidorFinalSinDni));
        cmd.Parameters.AddWithValue("auto_fact", dto.FacturarAutomaticoAlCobrar);
        cmd.Parameters.AddWithValue("ext", string.IsNullOrWhiteSpace(dto.BackupCarpetaExterna) ? DBNull.Value : dto.BackupCarpetaExterna.Trim());
        cmd.Parameters.AddWithValue("politica", politica);
        cmd.Parameters.AddWithValue("admin_modo_cajero", dto.AdminModoCajero);
        cmd.Parameters.AddWithValue("accesos_rapidos", (dto.AccesosRapidosPos ?? string.Empty).Trim());
        cmd.Parameters.AddWithValue("mon_act", Math.Clamp(dto.MonitorActivaSegundos, 10, 300));
        cmd.Parameters.AddWithValue("mon_par", Math.Clamp(dto.MonitorParadaMinutos, 1, 60));
        cmd.Parameters.AddWithValue("mon_off", Math.Clamp(dto.MonitorOfflineSegundos, 15, 300));
        cmd.Parameters.AddWithValue("mon_tope", Math.Max(0m, dto.MonitorTopeEfectivo));
        await cmd.ExecuteNonQueryAsync();
    }
}
