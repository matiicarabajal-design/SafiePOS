using Npgsql;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Compras;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Application.Productos;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class OperacionProduccionV12PostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public OperacionProduccionV12PostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private async Task<(long CatId, long UsuarioId, long ProveedorId)> AsegurarBaseAsync()
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();

        await using var cmdCat = new NpgsqlCommand("""
            INSERT INTO public.categorias (nombre, activo)
            VALUES ('Almacen V12', TRUE)
            ON CONFLICT DO NOTHING;
            SELECT id FROM public.categorias WHERE activo = TRUE ORDER BY id LIMIT 1;
            """, conn);
        var catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());

        await using var cmdUsr = new NpgsqlCommand("""
            SELECT id FROM public.usuarios ORDER BY id LIMIT 1;
            """, conn);
        var uidObj = await cmdUsr.ExecuteScalarAsync();
        long userId;
        if (uidObj is null || uidObj == DBNull.Value)
        {
            await using var cmdIns = new NpgsqlCommand("""
                INSERT INTO public.usuarios (username, password_hash, rol_id, activo, debe_cambiar_password)
                VALUES ('admin_v12', '$2a$11$abcdefghijklmnopqrstuv',
                        (SELECT id FROM public.roles WHERE UPPER(nombre) = 'ADMIN' LIMIT 1), TRUE, FALSE)
                RETURNING id;
                """, conn);
            userId = Convert.ToInt64(await cmdIns.ExecuteScalarAsync());
        }
        else
        {
            userId = Convert.ToInt64(uidObj);
        }

        await using var cmdProv = new NpgsqlCommand("""
            INSERT INTO public.proveedores (razon_social, activo)
            VALUES ('Distribuidora V12 S.A.', TRUE)
            RETURNING id;
            """, conn);
        var provId = Convert.ToInt64(await cmdProv.ExecuteScalarAsync());

        return (catId, userId, provId);
    }

    [Fact]
    public async Task EtiquetasPreciosModificados_TriggerSoloMarcaCuandoCambiaPrecioVenta()
    {
        var (catId, _, _) = await AsegurarBaseAsync();
        var prodRepo = new ProductoRepository(_db.ConnectionString);

        var idSinCambioPrecio = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, "7791234000011", "Yerba Sin Cambio Precio", "UN", 2500m, 5m));
        var idConCambioPrecio = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, "7791234000028", "Aceite Con Cambio Precio", "UN", 3200m, 5m));

        // Retrotraemos precio_actualizado_en a hace 5 días para simular catálogo preexistente
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                UPDATE public.productos
                SET precio_actualizado_en = NOW() - INTERVAL '5 days'
                WHERE id = ANY(@ids);
                """, conn);
            cmd.Parameters.AddWithValue("ids", new[] { idSinCambioPrecio, idConCambioPrecio });
            await cmd.ExecuteNonQueryAsync();
        }

        var corte = DateTimeOffset.UtcNow.AddMinutes(-1);

        // Cambiar SOLO stock mínimo NO debe marcar precio_actualizado_en
        await prodRepo.ActualizarStockMinimoAsync(idSinCambioPrecio, 12m);

        // Cambiar precio_venta SÍ debe disparar trg_productos_precio_actualizado
        await prodRepo.ActualizarAsync(idConCambioPrecio, new ActualizarProductoDto(
            catId, "7791234000028", "Aceite Con Cambio Precio", "UN", 3850m, true, 5m));

        var modificados = await prodRepo.ObtenerConPrecioModificadoAsync(corte);
        Assert.Contains(modificados, p => p.Id == idConCambioPrecio && p.PrecioVenta == 3850m);
        Assert.DoesNotContain(modificados, p => p.Id == idSinCambioPrecio);
    }

    [Fact]
    public async Task MonitorCajas_AlertaRetiroEfectivo_SeEnciendeAlSuperarTopeYSeApagaConRetiro()
    {
        var (catId, userId, _) = await AsegurarBaseAsync();
        var prodRepo = new ProductoRepository(_db.ConnectionString);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var cfgRepo = new ConfiguracionOperativaRepository(ds);

        // Persistir tope de efectivo en cajón en configuracion_operativa
        var cfgIni = await cfgRepo.ObtenerAsync();
        await cfgRepo.GuardarAsync(cfgIni with { MonitorTopeEfectivo = 50000m });
        var cfgUpd = await cfgRepo.ObtenerAsync();
        Assert.Equal(50000m, cfgUpd.MonitorTopeEfectivo);

        var prodId = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, "7791234000035", "Pack Gaseosas V12", "UN", 45000m, 0m));

        short numCaja = 18;
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, userId, numCaja, 10000m));
        await cajaRepo.RegistrarHeartbeatAsync(
            new HeartbeatTerminalRequestDto(1, numCaja, "Caja 18", cajaId, true, 0, 0, true),
            userId, "127.0.0.1");

        // Con $10.000 de fondo inicial todavía NO supera el tope de $50.000
        var umbrales = new MonitorCajaThresholds(30, 3, 45, cfgUpd.MonitorTopeEfectivo);
        var monAntes = (await cajaRepo.ObtenerMonitorCajasAsync(1, umbrales)).Single(c => c.NumeroCaja == numCaja);
        Assert.Equal(10000m, monAntes.EfectivoActual);
        Assert.False(monAntes.AlertaRetiroEfectivo);

        // Cobramos venta de $45.000 en efectivo (medioPagoId = 1) -> cajón pasa a $55.000 >= $50.000
        await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            SucursalId: 1,
            CajaId: cajaId,
            UsuarioId: userId,
            IdempotencyKey: Guid.NewGuid(),
            Descuento: 0m,
            Items: [new RegistrarVentaItemDto(prodId, 1m, 45000m, 20000m, 21m)],
            Pagos: [new RegistrarVentaPagoDto(1, 45000m, null)]));

        var monSuperado = (await cajaRepo.ObtenerMonitorCajasAsync(1, umbrales)).Single(c => c.NumeroCaja == numCaja);
        Assert.Equal(55000m, monSuperado.EfectivoActual);
        Assert.True(monSuperado.AlertaRetiroEfectivo);

        // Registramos retiro de seguridad de $30.000 -> cajón baja a $25.000 < $50.000 -> alerta apagada
        await cajaRepo.RegistrarMovimientoAsync(new RegistrarMovimientoCajaDto(
            cajaId, userId, "EGRESO", "RETIRO", 30000m, "Retiro parcial de seguridad"));

        var monPostRetiro = (await cajaRepo.ObtenerMonitorCajasAsync(1, umbrales)).Single(c => c.NumeroCaja == numCaja);
        Assert.Equal(25000m, monPostRetiro.EfectivoActual);
        Assert.False(monPostRetiro.AlertaRetiroEfectivo);

        // Limpiar caja abierta para no interferir con otros tests del fixture
        await cajaRepo.CerrarAsync(cajaId, 25000m);
    }

    [Fact]
    public async Task Compras_DetectaVentaAPerdidaYPermiteActualizarPrecioVentaMarcandoEtiqueta()
    {
        var (catId, userId, provId) = await AsegurarBaseAsync();
        var prodRepo = new ProductoRepository(_db.ConnectionString);
        var compraRepo = new CompraRepository(_db.ConnectionString);

        var prodPerdidaId = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, "7791234000042", "Fideos Margen Test", "UN", 1000m, 2m));
        var prodCorregidoId = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, "7791234000059", "Arroz Actualizado En Compra", "UN", 1200m, 2m));

        // Retrotraer timestamp de precio para comprobar luego que la compra marca el precio modificado
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                UPDATE public.productos
                SET precio_actualizado_en = NOW() - INTERVAL '3 days'
                WHERE id = ANY(@ids);
                """, conn);
            cmd.Parameters.AddWithValue("ids", new[] { prodPerdidaId, prodCorregidoId });
            await cmd.ExecuteNonQueryAsync();
        }

        var corte = DateTimeOffset.UtcNow.AddMinutes(-1);

        // Compra: prodPerdida sube costo a $1150 sin actualizar PV ($1000 -> pérdida);
        // prodCorregido sube costo a $1400 PERO actualiza PV a $1950 en el acto.
        await compraRepo.RegistrarCompraAsync(new RegistrarCompraDto(
            SucursalId: 1,
            ProveedorId: provId,
            UsuarioId: userId,
            NumeroComprobante: "FC-A-0001-9999",
            Observaciones: "Prueba margen v12",
            Items:
            [
                new CompraItemDto(prodPerdidaId, 10m, 1150m, NuevoPrecioVenta: null),
                new CompraItemDto(prodCorregidoId, 10m, 1400m, NuevoPrecioVenta: 1950m)
            ]));

        var alertas = await compraRepo.EvaluarAlertasMargenAsync([prodPerdidaId, prodCorregidoId]);
        var alerta = Assert.Single(alertas);
        Assert.Equal(prodPerdidaId, alerta.ProductoId);
        Assert.Equal(1150m, alerta.CostoNuevo);
        Assert.Equal(1000m, alerta.PrecioVentaActual);

        var prodAct = await prodRepo.ObtenerPorIdAsync(prodCorregidoId);
        Assert.NotNull(prodAct);
        Assert.Equal(1950m, prodAct!.PrecioVenta);
        Assert.Equal(1400m, prodAct.PrecioCosto);

        // Y el producto cuyo PV se actualizó en la compra aparece listo para Etiquetas modificadas hoy
        var paraEtiquetas = await prodRepo.ObtenerConPrecioModificadoAsync(corte);
        Assert.Contains(paraEtiquetas, p => p.Id == prodCorregidoId);
        Assert.DoesNotContain(paraEtiquetas, p => p.Id == prodPerdidaId);
    }
}
