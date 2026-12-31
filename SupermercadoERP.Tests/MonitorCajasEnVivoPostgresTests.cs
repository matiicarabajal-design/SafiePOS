using Npgsql;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class MonitorCajasEnVivoPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public MonitorCajasEnVivoPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    [Fact]
    public void MonitorCajaEvaluador_ClasificaCorrectamenteLos5EstadosConRelojServidor()
    {
        var ahora = new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);
        var umbrales = new MonitorCajaThresholds(ActivaSegundos: 30, ParadaMinutos: 3, OfflineSegundos: 45);

        // 1. ACTIVA por ítems en carrito (aunque la última acción haya sido hace 2 min)
        var (e1, d1, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: 10, cajaAbiertaEn: ahora.AddHours(-1),
            ultimoHeartbeatEn: ahora.AddSeconds(-8), ultimaActividadEn: ahora.AddMinutes(-2),
            ultimaVentaEn: null, itemsEnCarrito: 3, ventasOfflinePendientes: 0, umbrales);
        Assert.Equal("ACTIVA", e1);
        Assert.Contains("3 ítems", d1);

        // 2. ACTIVA por actividad reciente (<= 30s) con carrito vacío
        var (e2, _, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: 10, cajaAbiertaEn: ahora.AddHours(-1),
            ultimoHeartbeatEn: ahora.AddSeconds(-5), ultimaActividadEn: ahora.AddSeconds(-15),
            ultimaVentaEn: null, itemsEnCarrito: 0, ventasOfflinePendientes: 0, umbrales);
        Assert.Equal("ACTIVA", e2);

        // 3. LIBRE (entre 31s y 2m59s sin actividad)
        var (e3, _, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: 10, cajaAbiertaEn: ahora.AddHours(-1),
            ultimoHeartbeatEn: ahora.AddSeconds(-10), ultimaActividadEn: ahora.AddSeconds(-90),
            ultimaVentaEn: null, itemsEnCarrito: 0, ventasOfflinePendientes: 0, umbrales);
        Assert.Equal("LIBRE", e3);

        // 4. PARADA (>= 3 min sin actividad, terminal online y caja abierta)
        var (e4, d4, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: 10, cajaAbiertaEn: ahora.AddHours(-1),
            ultimoHeartbeatEn: ahora.AddSeconds(-10), ultimaActividadEn: ahora.AddMinutes(-7),
            ultimaVentaEn: null, itemsEnCarrito: 0, ventasOfflinePendientes: 0, umbrales);
        Assert.Equal("PARADA", e4);
        Assert.Contains("Parada hace 7 min", d4);

        // 5. SIN_CONEXION (> 45s sin heartbeat) destacando turno abierto y offline pendientes
        var (e5, d5, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: 10, cajaAbiertaEn: ahora.AddHours(-1),
            ultimoHeartbeatEn: ahora.AddSeconds(-120), ultimaActividadEn: ahora.AddSeconds(-120),
            ultimaVentaEn: null, itemsEnCarrito: 0, ventasOfflinePendientes: 2, umbrales);
        Assert.Equal("SIN_CONEXION", e5);
        Assert.Contains("turno abierto", d5);
        Assert.Contains("2 offline", d5);

        // 6. CERRADA (online pero sin caja abierta)
        var (e6, _, _, _) = MonitorCajaEvaluador.EvaluarEstado(
            ahora, cajaAbiertaId: null, cajaAbiertaEn: null,
            ultimoHeartbeatEn: ahora.AddSeconds(-5), ultimaActividadEn: ahora.AddSeconds(-5),
            ultimaVentaEn: null, itemsEnCarrito: 0, ventasOfflinePendientes: 0, umbrales);
        Assert.Equal("CERRADA", e6);
    }

    [Fact]
    public async Task MonitorCajasPostgres_PersisteHeartbeatSinFalsarActividadYUmbralesConfigurables()
    {
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var cfgRepo = new ConfiguracionOperativaRepository(ds);

        // 1. Persistir umbrales personalizados en configuracion_operativa
        var cfgIni = await cfgRepo.ObtenerAsync();
        Assert.Equal(30, cfgIni.MonitorActivaSegundos);
        Assert.Equal(3, cfgIni.MonitorParadaMinutos);
        Assert.Equal(45, cfgIni.MonitorOfflineSegundos);

        await cfgRepo.GuardarAsync(cfgIni with { MonitorActivaSegundos = 15, MonitorParadaMinutos = 5, MonitorOfflineSegundos = 60 });
        var cfgUpd = await cfgRepo.ObtenerAsync();
        Assert.Equal(15, cfgUpd.MonitorActivaSegundos);
        Assert.Equal(5, cfgUpd.MonitorParadaMinutos);
        Assert.Equal(60, cfgUpd.MonitorOfflineSegundos);

        // 2. Crear usuario y 2 terminales reales (Caja 91 abierta + activa; Caja 92 cerrada online)
        long userId, caja91Id;
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.usuarios (username, password_hash, rol_id, activo, debe_cambiar_password)
                VALUES (@u, 'hash', (SELECT id FROM public.roles WHERE nombre = 'CAJERO' LIMIT 1), TRUE, FALSE)
                RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("u", $"caj_mon_{Guid.NewGuid():N}"[..16]);
                userId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.cajas (sucursal_id, numero_caja, usuario_id, monto_inicial, estado, abierta_en)
                VALUES (1, 91, @u, 1000, 'ABIERTA', NOW() - INTERVAL '15 minutes')
                RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("u", userId);
                caja91Id = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
        }

        await cajaRepo.RegistrarHeartbeatAsync(new HeartbeatTerminalRequestDto(
            1, 91, "Caja 91 Express", caja91Id, true, 2, 0, true), userId, "192.168.1.51");
        await cajaRepo.RegistrarHeartbeatAsync(new HeartbeatTerminalRequestDto(
            1, 92, "Caja 92 Auxiliar", null, false, 0, 0, false), userId, "192.168.1.52");

        var monitor1 = await cajaRepo.ObtenerMonitorCajasAsync(1, new MonitorCajaThresholds(15, 3, 45));
        var c91 = Assert.Single(monitor1, x => x.NumeroCaja == 91);
        Assert.Equal("ACTIVA", c91.EstadoMonitor);
        Assert.Equal(2, c91.ItemsEnCarrito);
        Assert.Equal(caja91Id, c91.CajaAbiertaId);

        var c92 = Assert.Single(monitor1, x => x.NumeroCaja == 92);
        Assert.Equal("CERRADA", c92.EstadoMonitor);

        // 3. Simular que Caja 91 dejó de operar hace 10 minutos, y manda un heartbeat SIN actividad -> NO debe resetear ultima_actividad_en -> pasa a PARADA
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                UPDATE public.terminales_estado
                SET ultima_actividad_en = NOW() - INTERVAL '10 minutes', items_en_carrito = 0
                WHERE sucursal_id = 1 AND numero_caja = 91;
                """, conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await cajaRepo.RegistrarHeartbeatAsync(new HeartbeatTerminalRequestDto(
            1, 91, "Caja 91 Express", caja91Id, true, 0, 0, HuboActividadReciente: false), userId, "192.168.1.51");

        var monitor2 = await cajaRepo.ObtenerMonitorCajasAsync(1, new MonitorCajaThresholds(15, 3, 45));
        var c91Parada = Assert.Single(monitor2, x => x.NumeroCaja == 91);
        Assert.Equal("PARADA", c91Parada.EstadoMonitor);

        // 4. Desactivar Caja 92 la quita del monitor
        Assert.True(await cajaRepo.DesactivarTerminalMonitorAsync(1, 92));
        var monitor3 = await cajaRepo.ObtenerMonitorCajasAsync(1, new MonitorCajaThresholds(15, 3, 45));
        Assert.DoesNotContain(monitor3, x => x.NumeroCaja == 92);

        // Limpieza: cerrar caja 91 y restaurar umbrales default
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE public.cajas SET estado = 'CERRADA' WHERE id = @id;", conn);
            cmd.Parameters.AddWithValue("id", caja91Id);
            await cmd.ExecuteNonQueryAsync();
        }
        await cfgRepo.GuardarAsync(cfgIni);
    }
}
