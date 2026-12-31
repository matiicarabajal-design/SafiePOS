using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SupermercadoERP.Api.Controllers;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class FallasCriticasPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public FallasCriticasPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private async Task<long> CrearUsuarioAsync(string username, string rol = "SUPERVISOR")
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        return (await auth.CrearUsuarioAsync(username, hash, rol, debeCambiarPassword: false))!.Value;
    }

    private async Task<long> CrearProductoConStockAsync(string prefijo, decimal precioVenta, decimal stockInicial = 50m)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();

        await using var cmdCat = new NpgsqlCommand(
            "INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
        cmdCat.Parameters.AddWithValue("n", $"Cat_{prefijo}");
        var catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());

        await using var cmdProd = new NpgsqlCommand("""
            INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                   es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
            VALUES (@cat, @ci, @cb, @desc, 'UN', FALSE, 21.00, @costo, @precio, 1, TRUE, @costo)
            RETURNING id;
            """, conn);
        cmdProd.Parameters.AddWithValue("cat", catId);
        cmdProd.Parameters.AddWithValue("ci", $"CI_{prefijo}");
        cmdProd.Parameters.AddWithValue("cb", $"779{Random.Shared.Next(100000000, 999999999)}");
        cmdProd.Parameters.AddWithValue("desc", $"Prod {prefijo}");
        cmdProd.Parameters.AddWithValue("costo", Math.Round(precioVenta * 0.6m, 2));
        cmdProd.Parameters.AddWithValue("precio", precioVenta);
        var prodId = Convert.ToInt64(await cmdProd.ExecuteScalarAsync());

        await using var cmdStock = new NpgsqlCommand(
            "INSERT INTO stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, @cant);", conn);
        cmdStock.Parameters.AddWithValue("p", prodId);
        cmdStock.Parameters.AddWithValue("cant", stockInicial);
        await cmdStock.ExecuteNonQueryAsync();

        return prodId;
    }

    [Fact]
    public async Task Falla1_ReintentoCobro_MismaIdempotencyKeyConCarritoModificado_DebeRechazarse()
    {
        var tag = $"f1_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_u");
        var prodA = await CrearProductoConStockAsync($"{tag}_a", 1000m);
        var prodB = await CrearProductoConStockAsync($"{tag}_b", 1500m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(5000, 5400), 1000m));
        try
        {
            var idemKey = Guid.NewGuid();
            var v1 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaId,
                UsuarioId: uid,
                IdempotencyKey: idemKey,
                Descuento: 0m,
                Items: [new RegistrarVentaItemDto(prodA, 1m, 1000m, 600m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(1, 1000m, null)]
            ));
            Assert.Equal(1000m, v1.Total);

            // Reintento con exactamente el mismo contenido -> idempotente OK
            var v1Retry = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaId,
                UsuarioId: uid,
                IdempotencyKey: idemKey,
                Descuento: 0m,
                Items: [new RegistrarVentaItemDto(prodA, 1m, 1000m, 600m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(1, 1000m, null)]
            ));
            Assert.Equal(v1.Id, v1Retry.Id);

            // Reintento con la MISMA clave pero carrito modificado (se agregó prodB) -> DEBE RECHAZARSE
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                    SucursalId: 1,
                    CajaId: cajaId,
                    UsuarioId: uid,
                    IdempotencyKey: idemKey,
                    Descuento: 0m,
                    Items:
                    [
                        new RegistrarVentaItemDto(prodA, 1m, 1000m, 600m, 21m),
                        new RegistrarVentaItemDto(prodB, 1m, 1500m, 900m, 21m)
                    ],
                    Pagos: [new RegistrarVentaPagoDto(1, 2500m, null)]
                )));

            // Consulta de existencia por idempotency_key antes de liberar manualmente
            var encontrada = await ventaRepo.ObtenerPorIdempotencyKeyAsync(idemKey);
            Assert.NotNull(encontrada);
            Assert.Equal(v1.Id, encontrada!.Id);
            Assert.Equal(1000m, encontrada.Total);

            var inexistente = await ventaRepo.ObtenerPorIdempotencyKeyAsync(Guid.NewGuid());
            Assert.Null(inexistente);

            // Verificar también la capa HTTP (VentasController): 409 Conflict por contenido distinto y 200/404 en por-idempotency-key
            var ctrl = new VentasController(ventaRepo, null!, new SupervisorTokenService());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, uid.ToString()), new Claim(ClaimTypes.Role, "SUPERVISOR")], "Test");
            ctrl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };

            Assert.IsType<OkObjectResult>(await ctrl.ObtenerPorIdempotencyKey(idemKey));
            Assert.IsType<NotFoundObjectResult>(await ctrl.ObtenerPorIdempotencyKey(Guid.NewGuid()));
            Assert.IsType<ConflictObjectResult>(await ctrl.RegistrarVenta(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaId,
                UsuarioId: uid,
                IdempotencyKey: idemKey,
                Descuento: 50m,
                Items: [new RegistrarVentaItemDto(prodA, 1m, 1000m, 600m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(1, 950m, null)]
            )));

            // Verificar persistencia de bloqueo tras reinicio (PosStatePersistenceService)
            var tmpState = Path.Combine(Path.GetTempPath(), $"pos_state_test_{Guid.NewGuid():N}.json");
            try
            {
                var estado = new PosEstadoPersistido(
                    UltimoNumeroTicketEspera: 0,
                    CarritoActivo: [new PosItemPersistido(prodA, "Prod A", 1000m, 600m, 21m, 1m, "0")],
                    DescuentoTexto: "10",
                    TipoDescuento: "%",
                    ClienteId: 42,
                    TicketsEnEspera: [],
                    VentaIdempotencyKey: idemKey,
                    CobroPendienteReintento: true,
                    PagosCombinados: [new PagoPosPersistido(2, "DEBITO", 900m, 5, "Visa Débito")],
                    MontoRecibidoTexto: "1000",
                    MedioPagoId: 2,
                    TarjetaId: 5,
                    ListaPrecioId: 3
                );
                PosStatePersistenceService.Guardar(estado, tmpState);
                var cargado = PosStatePersistenceService.Cargar(tmpState);
                Assert.NotNull(cargado);
                Assert.True(cargado!.CobroPendienteReintento);
                Assert.Equal(idemKey, cargado.VentaIdempotencyKey);
                Assert.Equal((short)2, cargado.MedioPagoId);
                Assert.Equal(5L, cargado.TarjetaId);
                Assert.Equal(3L, cargado.ListaPrecioId);
                Assert.Equal(42L, cargado.ClienteId);
                Assert.Single(cargado.PagosCombinados!);
            }
            finally
            {
                PosStatePersistenceService.Limpiar(tmpState);
            }
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 2000m);
        }
    }

    [Fact]
    public async Task Falla2_DevolucionVentaFiada_NoDebeDevolverEfectivoPorLoNoPagado()
    {
        var tag = $"f2_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_u");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var clienteId = await clienteRepo.CrearAsync(new CrearClienteDto(
            $"Cli {tag}", "20100200301", null, null, null, 10000m));
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(5401, 5800), 2000m));

        try
        {
            // Venta 100% fiada ($1000), cliente pagó $0
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaId,
                UsuarioId: uid,
                IdempotencyKey: Guid.NewGuid(),
                Descuento: 0m,
                Items: [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(6, 1000m, null)],
                ClienteId: clienteId
            ));
            Assert.Equal(1000m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);

            // Intentar devolver 1 unidad pidiendo EFECTIVO (medio 1)
            await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                VentaId: venta.Id,
                CajaId: cajaId,
                UsuarioId: uid,
                MedioPagoId: 1,
                Motivo: "Devolución producto fiado sin pagar",
                Items: [new RegistrarDevolucionItemDto(prodId, 1m)]
            ));

            // Debe haber reducido la deuda a $0 y NO haber entregado efectivo de la caja
            var cli = await clienteRepo.ObtenerPorIdAsync(clienteId);
            var arqueo = await cajaRepo.ObtenerArqueoAsync(cajaId);
            Assert.Equal(0m, cli!.SaldoActual);
            Assert.Equal(0m, arqueo!.DevolucionesEfectivo);
            Assert.Equal(2000m, arqueo.MontoEsperadoEfectivo);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 2000m);
        }
    }

    [Fact]
    public async Task Falla2b_DevolucionVentaFiadaPagadaEnParte_ReduceDeudaPrimeroYDevuelveSoloLoPagado()
    {
        var tag = $"f2b_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_u");
        var prodId = await CrearProductoConStockAsync(tag, 100m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var clienteId = await clienteRepo.CrearAsync(new CrearClienteDto(
            $"Cli {tag}", "20100200302", null, null, null, 10000m));
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(5401, 5800), 2000m));

        try
        {
            // Venta fiada de 10 unidades ($1000)
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaId,
                UsuarioId: uid,
                IdempotencyKey: Guid.NewGuid(),
                Descuento: 0m,
                Items: [new RegistrarVentaItemDto(prodId, 10m, 100m, 60m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(6, 1000m, null)],
                ClienteId: clienteId
            ));

            // Cliente abona $600 en efectivo -> deuda pendiente $400
            await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
                clienteId, uid, 600m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Pago parcial"));
            Assert.Equal(400m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);

            // Cliente devuelve 7 unidades ($700) pidiendo EFECTIVO:
            // $400 cancelan la deuda pendiente y SOLO $300 salen en efectivo de la caja.
            var dev = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                VentaId: venta.Id,
                CajaId: cajaId,
                UsuarioId: uid,
                MedioPagoId: 1,
                Motivo: "Devolución parcial fiado pagado en parte",
                Items: [new RegistrarDevolucionItemDto(prodId, 7m)]
            ));

            Assert.Equal(700m, dev.TotalReintegrado);
            Assert.Equal(400m, dev.MontoDescontadoCuentaCorriente);
            Assert.Equal(300m, dev.MontoReintegradoMedio);

            var cli = await clienteRepo.ObtenerPorIdAsync(clienteId);
            var arqueo = await cajaRepo.ObtenerArqueoAsync(cajaId);
            Assert.Equal(0m, cli!.SaldoActual);
            Assert.Equal(300m, arqueo!.DevolucionesEfectivo);
            // Esperado: 2000 inicial + 600 cobro CC - 300 devolucion efectivo = 2300
            Assert.Equal(2300m, arqueo.MontoEsperadoEfectivo);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 2300m);
        }
    }

    [Fact]
    public async Task Falla3_AnulacionVentaCajaCerrada_NoModificaArqueoCerradoYRegistraEgresoEnCajaActual()
    {
        var tag = $"f3_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_u");
        var prodId = await CrearProductoConStockAsync(tag, 1500m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);

        var nroCaja = (short)Random.Shared.Next(5801, 6200);
        var caja1 = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, nroCaja, 1000m));

        var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            SucursalId: 1,
            CajaId: caja1,
            UsuarioId: uid,
            IdempotencyKey: Guid.NewGuid(),
            Descuento: 0m,
            Items: [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
            Pagos: [new RegistrarVentaPagoDto(1, 1500m, null)]
        ));

        // Cerrar Caja 1 exactamente cuadrada ($1000 inicial + $1500 efectivo = $2500)
        var cierre1 = await cajaRepo.CerrarAsync(caja1, 2500m);
        Assert.NotNull(cierre1);
        Assert.Equal(0m, cierre1!.Diferencia);

        // Sin ninguna caja abierta, anular una venta en efectivo de una caja cerrada DEBE rechazarse
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.AnularVentaAsync(venta.Id, uid, "Anulación sin caja abierta"));

        // Abrir Caja 2 (turno actual) y anular la venta
        var caja2 = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, nroCaja, 5000m));
        try
        {
            Assert.True(await ventaRepo.AnularVentaAsync(venta.Id, uid, "Anulación en turno siguiente"));

            // El arqueo de Caja 1 (ya cerrada) NO debe haberse alterado
            var arqueo1 = await cajaRepo.ObtenerArqueoAsync(caja1);
            Assert.NotNull(arqueo1);
            Assert.Equal(1500m, arqueo1!.VentasEfectivo);
            Assert.Equal(2500m, arqueo1.MontoEsperadoEfectivo);
            Assert.Equal(0m, arqueo1.Diferencia);

            // Caja 2 (actual) DEBE registrar el egreso de $1500
            var arqueo2 = await cajaRepo.ObtenerArqueoAsync(caja2);
            Assert.NotNull(arqueo2);
            Assert.Equal(1500m, arqueo2!.EgresosManuales);
            Assert.Equal(3500m, arqueo2.MontoEsperadoEfectivo);
        }
        finally
        {
            await cajaRepo.CerrarAsync(caja2, 3500m);
        }
    }

    [Fact]
    public async Task Falla4_DevolucionEfectivo_SinCajaODeOtroUsuario_DebeRechazarse()
    {
        var tag = $"f4_{Guid.NewGuid():N}"[..12];
        var userA = await CrearUsuarioAsync($"{tag}_a");
        var userB = await CrearUsuarioAsync($"{tag}_b");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);

        var baseNro = (short)Random.Shared.Next(6201, 6600);
        var cajaA = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, userA, baseNro, 1000m));
        var cajaB = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, userB, (short)(baseNro + 1), 1000m));

        try
        {
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                SucursalId: 1,
                CajaId: cajaA,
                UsuarioId: userA,
                IdempotencyKey: Guid.NewGuid(),
                Descuento: 0m,
                Items: [new RegistrarVentaItemDto(prodId, 2m, 1000m, 600m, 21m)],
                Pagos: [new RegistrarVentaPagoDto(1, 2000m, null)]
            ));

            // 1. Devolución en efectivo SIN caja_id -> DEBE rechazarse
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                    VentaId: venta.Id,
                    CajaId: null,
                    UsuarioId: userA,
                    MedioPagoId: 1,
                    Motivo: "Sin caja",
                    Items: [new RegistrarDevolucionItemDto(prodId, 1m)]
                )));

            // 2. Devolución en efectivo usando la caja de OTRO usuario (cajaB) -> DEBE rechazarse con UnauthorizedAccessException
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                    VentaId: venta.Id,
                    CajaId: cajaB,
                    UsuarioId: userA,
                    MedioPagoId: 1,
                    Motivo: "Caja ajena",
                    Items: [new RegistrarDevolucionItemDto(prodId, 1m)]
                )));
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaA, 3000m);
            await cajaRepo.CerrarAsync(cajaB, 1000m);
        }
    }

    private async Task ConfigurarPoliticaFiadoAsync(string politica)
    {
        await using var dataSource = NpgsqlDataSource.Create(_db.ConnectionString);
        var repo = new ConfiguracionOperativaRepository(dataSource);
        var actual = await repo.ObtenerAsync();
        await repo.GuardarAsync(actual with { PoliticaAnulacionFiadoPagado = politica });
    }

    [Fact]
    public async Task Falla5_AnulacionFiadoPagadoEnParte_TodasLasPoliticasConfigurables()
    {
        var tag = $"f5_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_u");
        var prodId = await CrearProductoConStockAsync(tag, 1000m, stockInicial: 100m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(6601, 7000), 2000m));
        decimal efectivoEsperado = 2000m;

        try
        {
            // --- 1. Política SALDO_A_FAVOR ---
            await ConfigurarPoliticaFiadoAsync(PoliticasAnulacionFiado.SaldoAFavor);
            var cliA = await clienteRepo.CrearAsync(new CrearClienteDto($"CliA {tag}", "20200300405", null, null, null, 10000m));
            var vA = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null)], ClienteId: cliA));
            await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(cliA, uid, 600m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Pago parcial A"));
            efectivoEsperado += 600m;

            Assert.True(await ventaRepo.AnularVentaAsync(vA.Id, uid, "Anulación saldo a favor"));
            Assert.Equal(-600m, (await clienteRepo.ObtenerPorIdAsync(cliA))!.SaldoActual);
            // No se puede desactivar cliente con saldo a favor pendiente
            await Assert.ThrowsAsync<InvalidOperationException>(() => clienteRepo.EliminarAsync(cliA));
            // Próxima compra fiada de $1000 consume automáticamente los $600 a favor -> deuda $400
            await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null)], ClienteId: cliA));
            Assert.Equal(400m, (await clienteRepo.ObtenerPorIdAsync(cliA))!.SaldoActual);

            // --- 2. Política DEVOLVER_EFECTIVO ---
            await ConfigurarPoliticaFiadoAsync(PoliticasAnulacionFiado.DevolverEfectivo);
            var cliB = await clienteRepo.CrearAsync(new CrearClienteDto($"CliB {tag}", "20200300406", null, null, null, 10000m));
            var vB = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null)], ClienteId: cliB));
            await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(cliB, uid, 600m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Pago parcial B"));
            efectivoEsperado += 600m;

            Assert.True(await ventaRepo.AnularVentaAsync(vB.Id, uid, "Anulación devolver efectivo", cajaId));
            efectivoEsperado -= 600m;
            Assert.Equal(0m, (await clienteRepo.ObtenerPorIdAsync(cliB))!.SaldoActual);
            var arqTrasB = await cajaRepo.ObtenerArqueoAsync(cajaId);
            Assert.Equal(600m, arqTrasB!.EgresosManuales);
            Assert.Equal(efectivoEsperado, arqTrasB.MontoEsperadoEfectivo);

            // --- 3. Política ELEGIBLE ---
            await ConfigurarPoliticaFiadoAsync(PoliticasAnulacionFiado.Elegible);
            var cliC = await clienteRepo.CrearAsync(new CrearClienteDto($"CliC {tag}", "20200300407", null, null, null, 10000m));
            var vC = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null)], ClienteId: cliC));
            await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(cliC, uid, 600m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Pago parcial C"));
            efectivoEsperado += 600m;

            // Sin indicar resolución -> rechazado
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.AnularVentaAsync(vC.Id, uid, "Sin resolución explícita", cajaId));

            // Indicando DEVOLVER_EFECTIVO -> devuelve $600 en caja y deja deuda $0
            Assert.True(await ventaRepo.AnularVentaAsync(vC.Id, uid, "Elegible -> efectivo", cajaId, PoliticasAnulacionFiado.DevolverEfectivo));
            efectivoEsperado -= 600m;
            Assert.Equal(0m, (await clienteRepo.ObtenerPorIdAsync(cliC))!.SaldoActual);
            Assert.Equal(efectivoEsperado, (await cajaRepo.ObtenerArqueoAsync(cajaId))!.MontoEsperadoEfectivo);

            // --- 4. Política SOLO_DEVOLUCIONES ---
            await ConfigurarPoliticaFiadoAsync(PoliticasAnulacionFiado.SoloDevoluciones);
            var cliD = await clienteRepo.CrearAsync(new CrearClienteDto($"CliD {tag}", "20200300408", null, null, null, 10000m));
            var vD = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null)], ClienteId: cliD));
            await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(cliD, uid, 600m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Pago parcial D"));
            efectivoEsperado += 600m;

            // Bloquea anulación directa y redirige a Devoluciones
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.AnularVentaAsync(vD.Id, uid, "Intento anular con SOLO_DEVOLUCIONES", cajaId));

            // Mediante Devoluciones sí resuelve: $400 cancelan deuda + $600 vuelven en efectivo
            var devD = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                vD.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Devolución total por política",
                Items: [new RegistrarDevolucionItemDto(prodId, 1m)]));
            efectivoEsperado -= 600m;
            Assert.Equal(400m, devD.MontoDescontadoCuentaCorriente);
            Assert.Equal(600m, devD.MontoReintegradoMedio);
            Assert.Equal(0m, (await clienteRepo.ObtenerPorIdAsync(cliD))!.SaldoActual);
            Assert.Equal(efectivoEsperado, (await cajaRepo.ObtenerArqueoAsync(cajaId))!.MontoEsperadoEfectivo);
        }
        finally
        {
            await ConfigurarPoliticaFiadoAsync(PoliticasAnulacionFiado.Elegible);
            await cajaRepo.CerrarAsync(cajaId, efectivoEsperado);
        }
    }
}
