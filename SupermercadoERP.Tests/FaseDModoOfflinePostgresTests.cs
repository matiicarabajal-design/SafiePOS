using Npgsql;
using SupermercadoERP.Application.Offline;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class FaseDModoOfflinePostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public FaseDModoOfflinePostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    [Fact]
    public void OfflineStoreSqlite_CacheaCatalogoSesionYColaFifoAtomica()
    {
        var tmpDb = Path.Combine(Path.GetTempPath(), $"safie_offline_test_{Guid.NewGuid():N}.db");
        try
        {
            var store = new OfflineStoreService(tmpDb);
            var ahora = DateTimeOffset.UtcNow;

            var guardados = store.GuardarCatalogoDelta(new SyncCatalogoResponseDto(
                ServidorEn: ahora,
                EsDelta: false,
                Productos: [
                    new ProductoSyncDto(10, "7790001000011", ["7790001999999"], "Galletitas Offline", 1, "UN", 1450m, 900m, 21m, true, ahora)
                ],
                ListasPrecios: [],
                Promociones: [],
                Combos: []));

            Assert.Equal(1, guardados);
            Assert.NotNull(store.ObtenerUltimaSyncCatalogoUtc());

            // Búsqueda por código principal y por EAN alternativo
            var p1 = store.BuscarPorCodigoEnCache("7790001000011");
            Assert.NotNull(p1);
            Assert.Equal("Galletitas Offline", p1!.Descripcion);
            var pAlt = store.BuscarPorCodigoEnCache("7790001999999");
            Assert.NotNull(pAlt);
            Assert.Equal(10, pAlt!.Id);

            // Snapshot de sesión (sin contraseña, válido 12h)
            store.GuardarSesionActiva(1, "cajero1", "CAJERO", 55, 1, 2);
            var ses = store.ObtenerSesionValida();
            Assert.NotNull(ses);
            Assert.Equal(55, ses!.CajaIdAbierta);

            // Cola FIFO de ventas offline
            var k1 = Guid.NewGuid();
            var k2 = Guid.NewGuid();
            var req1 = new SincronizarVentaOfflineRequestDto(
                new RegistrarVentaDto(1, 55, 1, k1, 0m,
                    [new RegistrarVentaItemDto(10, 1m, 1450m, 900m, 21m, 0m)],
                    [new RegistrarVentaPagoDto(1, 1450m, null)]),
                "Caja 2", ahora);
            var req2 = new SincronizarVentaOfflineRequestDto(
                new RegistrarVentaDto(1, 55, 1, k2, 0m,
                    [new RegistrarVentaItemDto(10, 2m, 1450m, 900m, 21m, 0m)],
                    [new RegistrarVentaPagoDto(1, 2900m, null)]),
                "Caja 2", ahora.AddSeconds(30));

            var s1 = store.EncolarVentaOffline(k1, req1, 1450m, "EFECTIVO");
            var s2 = store.EncolarVentaOffline(k2, req2, 2900m, "EFECTIVO");
            Assert.Equal(1, s1);
            Assert.Equal(2, s2);

            var pend = store.ObtenerPendientesFifo();
            Assert.Equal(2, pend.Count);
            Assert.Equal(k1, pend[0].IdempotencyKey);
            Assert.Equal(k2, pend[1].IdempotencyKey);

            store.MarcarSincronizada(k1, 901);
            store.MarcarConflicto(k2, "Caja cerrada remotamente");
            Assert.Equal((0, 1), store.ContarPendientesYConflictos());
        }
        finally
        {
            if (File.Exists(tmpDb)) File.Delete(tmpDb);
        }
    }

    [Fact]
    public async Task SincronizarVentaOffline_IdempotenciaStockNegativoDiferenciaPrecioYConflictoCajaCerrada()
    {
        var repo = new VentaRepository(_db.ConnectionString);
        long userId, catId, prodId, cajaAbiertaId, cajaCerradaId;

        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.usuarios (username, password_hash, rol_id, activo, debe_cambiar_password)
                VALUES (@u, 'hash', (SELECT id FROM public.roles WHERE nombre = 'ADMIN' LIMIT 1), TRUE, FALSE) RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("u", $"usr_off_{Guid.NewGuid():N}"[..16]);
                userId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand("INSERT INTO public.categorias (nombre) VALUES (@n) RETURNING id;", conn))
            {
                cmd.Parameters.AddWithValue("n", $"CatOff_{Guid.NewGuid():N}"[..16]);
                catId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.productos (categoria_id, codigo_interno, codigo_barras, descripcion, precio_venta, precio_costo, unidad_medida, activo)
                VALUES (@cat, @c, @c, 'Yerba Offline Test', 2500, 1500, 'UN', TRUE) RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("cat", catId);
                cmd.Parameters.AddWithValue("c", $"OFF_{Guid.NewGuid():N}"[..16]);
                prodId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, 1) ON CONFLICT (sucursal_id, producto_id) DO UPDATE SET cantidad = 1;", conn))
            {
                cmd.Parameters.AddWithValue("p", prodId);
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.cajas (sucursal_id, numero_caja, usuario_id, monto_inicial, estado) VALUES (1, 77, @u, 0, 'ABIERTA') RETURNING id;", conn))
            {
                cmd.Parameters.AddWithValue("u", userId);
                cajaAbiertaId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.cajas (sucursal_id, numero_caja, usuario_id, monto_inicial, estado) VALUES (1, 78, @u, 0, 'CERRADA') RETURNING id;", conn))
            {
                cmd.Parameters.AddWithValue("u", userId);
                cajaCerradaId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
        }

        // 1. Venta offline cobrada a $2000 (catálogo ya subió a $2500) por 3 unidades (stock era 1 -> queda -2):
        //    El servidor acepta el precio cobrado, permite stock negativo auditado y registra SINCRONIZACION_OFFLINE
        var key1 = Guid.NewGuid();
        var req1 = new SincronizarVentaOfflineRequestDto(
            Venta: new RegistrarVentaDto(1, cajaAbiertaId, userId, key1, 0m,
                [new RegistrarVentaItemDto(prodId, 3m, 2000m, 1500m, 21m, 0m)],
                [new RegistrarVentaPagoDto(1, 6000m, null)]),
            TerminalNombre: "Caja 77",
            FechaHoraLocal: DateTimeOffset.UtcNow.AddMinutes(-15),
            SecuenciaLocal: 1);

        var r1 = await repo.SincronizarVentaOfflineAsync(req1);
        Assert.Equal("SINCRONIZADA", r1.Estado);
        Assert.NotNull(r1.VentaId);
        Assert.NotNull(r1.Alertas);
        Assert.Contains(r1.Alertas!, a => a.Contains("stock -2"));
        Assert.Contains(r1.Alertas!, a => a.Contains("Precio cambiado"));

        // 2. Reintento con el mismo IdempotencyKey -> YA_SINCRONIZADA (cero duplicados)
        var r1Dup = await repo.SincronizarVentaOfflineAsync(req1);
        Assert.Equal("YA_SINCRONIZADA", r1Dup.Estado);
        Assert.Equal(r1.VentaId, r1Dup.VentaId);

        // 3. Cuenta Corriente (fiado) en offline es rechazada por el servidor
        var reqFiado = req1 with
        {
            Venta = req1.Venta with { IdempotencyKey = Guid.NewGuid(), Pagos = [new RegistrarVentaPagoDto(6, 6000m, null)] }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SincronizarVentaOfflineAsync(reqFiado));

        // 4. Caja cerrada remotamente durante el corte -> pasa a CONFLICTO y se puede resolver
        var keyConf = Guid.NewGuid();
        var reqConf = new SincronizarVentaOfflineRequestDto(
            Venta: new RegistrarVentaDto(1, cajaCerradaId, userId, keyConf, 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 2500m, 1500m, 21m, 0m)],
                [new RegistrarVentaPagoDto(1, 2500m, null)]),
            TerminalNombre: "Caja 78",
            FechaHoraLocal: DateTimeOffset.UtcNow.AddMinutes(-10),
            SecuenciaLocal: 2);

        var rConf = await repo.SincronizarVentaOfflineAsync(reqConf);
        Assert.Equal("CONFLICTO", rConf.Estado);
        Assert.NotNull(rConf.ConflictoId);

        var pendientes = await repo.ListarConflictosOfflineAsync("PENDIENTE");
        Assert.Contains(pendientes, c => c.Id == rConf.ConflictoId);

        Assert.True(await repo.ResolverConflictoOfflineAsync(rConf.ConflictoId!.Value, userId, "RESUELTO", "Conciliado en caja siguiente"));

        // Comprobante provisorio offline nunca muestra CAE
        var ticketOff = TicketService.ConstruirTextoComprobanteProvisorioOffline(
            1, key1, DateTimeOffset.Now, "Caja 77", "admin",
            [("Yerba Offline Test", 3m, 2000m, 0m, 6000m)], 6000m, 0m, 6000m, "EFECTIVO", 0m);
        Assert.Contains("COMPROBANTE PROVISORIO", ticketOff);
        Assert.Contains("MODO OFFLINE", ticketOff);
        Assert.DoesNotContain("CAE:", ticketOff);

        // Verificar endpoint SyncController (delta sync real contra PostgreSQL)
        await using (var ds = NpgsqlDataSource.Create(_db.ConnectionString))
        {
            var syncCtrl = new SupermercadoERP.Api.Controllers.SyncController(ds, new PromocionRepository(ds));
            var syncRes = await syncCtrl.ObtenerCatalogo(desde: null);
            var okSync = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(syncRes.Result);
            var syncDto = Assert.IsType<SyncCatalogoResponseDto>(okSync.Value);
            Assert.Contains(syncDto.Productos, p => p.Id == prodId && p.PrecioVenta == 2500m);
        }

        // Cerrar caja abierta de test
        await using var conn2 = new NpgsqlConnection(_db.ConnectionString);
        await conn2.OpenAsync();
        await using var cmdClose = new NpgsqlCommand("UPDATE public.cajas SET estado = 'CERRADA' WHERE id = @id;", conn2);
        cmdClose.Parameters.AddWithValue("id", cajaAbiertaId);
        await cmdClose.ExecuteNonQueryAsync();
    }
}
