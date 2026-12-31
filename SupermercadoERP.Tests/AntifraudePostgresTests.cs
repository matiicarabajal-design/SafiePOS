using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermercadoERP.Api.Controllers;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Productos;
using SupermercadoERP.Application.Stock;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class AntifraudePostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public AntifraudePostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private static ControllerContext CrearContexto(long uid, string username, string rol, string ip = "192.168.1.99")
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, uid.ToString()),
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.Role, rol)
        ], "Test");
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        return new ControllerContext { HttpContext = http };
    }

    [Fact]
    public async Task OperacionesSospechosas_SeAuditanYSeFiltranEnResumenYListado()
    {
        var tag = $"af_{Guid.NewGuid():N}"[..10];
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        var adminId = (await auth.CrearUsuarioAsync($"adm_{tag}", hash, "ADMIN", debeCambiarPassword: false))!.Value;

        await using var dataSource = NpgsqlDataSource.Create(_db.ConnectionString);
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
            .Build();
        var audSvc = new AuditoriaService(cfg);
        var audRepo = new AuditoriaRepository(dataSource);
        var supTokens = new SupervisorTokenService();

        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var prodRepo = new ProductoRepository(_db.ConnectionString);
        var codAltRepo = new CodigoAlternativoRepository(dataSource);
        var stockRepo = new StockRepository(_db.ConnectionString);
        var cliRepo = new ClienteRepository(_db.ConnectionString);
        var cfgOpRepo = new ConfiguracionOperativaRepository(dataSource);

        // Crear categoría y producto inicial ($2000)
        long catId;
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmdCat = new NpgsqlCommand("INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
            cmdCat.Parameters.AddWithValue("n", $"Cat_{tag}");
            catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());
        }

        var prodId = await prodRepo.CrearAsync(new CrearProductoDto(
            catId, $"779{Random.Shared.Next(100000000, 999999999)}", $"Fernet {tag}", "UN", 2000m, 2m));
        await stockRepo.RegistrarMovimientoAsync(new RegistrarMovimientoStockDto(1, prodId, adminId, "COMPRA", 20m, null, "Inicial"));

        var ctx = CrearContexto(adminId, $"adm_{tag}", "ADMIN", "10.0.0.77");

        // 1. Baja manual de precio ($2000 -> $1000) -> BAJA_PRECIO_PRODUCTO
        var prodCtrl = new ProductosController(prodRepo, codAltRepo, audSvc) { ControllerContext = ctx };
        var prodActual = await prodRepo.ObtenerPorIdAsync(prodId);
        Assert.IsType<NoContentResult>(await prodCtrl.Actualizar(prodId, new ActualizarProductoDto(
            catId, prodActual!.CodigoBarras, prodActual.Descripcion, "UN", 1000m, true, 2m)));

        // 2. Ajuste de stock negativo / MERMA -> AJUSTE_STOCK_NEGATIVO
        var stockCtrl = new StockController(stockRepo, audSvc) { ControllerContext = ctx };
        Assert.IsType<CreatedAtActionResult>(await stockCtrl.RegistrarMovimiento(
            new RegistrarMovimientoStockDto(1, prodId, adminId, "MERMA", -3m, null, $"Rotura {tag}")));

        // 3. Abrir caja, venta con descuento >10% (25%), devolución parcial, anulación y egreso + faltante al cerrar
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, adminId, (short)Random.Shared.Next(7100, 7500), 1000m));
        var ventasCtrl = new VentasController(ventaRepo, null!, supTokens, audSvc) { ControllerContext = ctx };

        var resV1 = await ventasCtrl.RegistrarVenta(new RegistrarVentaDto(
            1, cajaId, adminId, Guid.NewGuid(), Descuento: 500m,
            [new RegistrarVentaItemDto(prodId, 2m, 1000m, 600m, 21m, 0m)],
            [new RegistrarVentaPagoDto(1, 1500m, null)]));
        var v1Obj = Assert.IsType<ObjectResult>(resV1);
        Assert.Equal(201, v1Obj.StatusCode);
        var v1Id = (long)v1Obj.Value!.GetType().GetProperty("id")!.GetValue(v1Obj.Value)!;

        // Devolución parcial -> DEVOLUCION_VENTA
        await ventasCtrl.RegistrarDevolucion(v1Id, new RegistrarDevolucionDto(
            v1Id, cajaId, adminId, 1, $"Dev {tag}", [new RegistrarDevolucionItemDto(prodId, 1m)]));

        // Venta 2 sin devoluciones -> anulación -> ANULAR_VENTA
        var v2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, adminId, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 1m, 1000m, 600m, 21m)],
            [new RegistrarVentaPagoDto(1, 1000m, null)]));
        await ventasCtrl.Anular(v2.Id, new AnularVentaRequestDto($"Motivo {tag}", cajaId));

        // Egreso manual de caja + cierre con faltante -> EGRESO_CAJA_MANUAL y DIFERENCIA_ARQUEO_CAJA
        var cajasCtrl = new CajasController(cajaRepo, supTokens, cfgOpRepo, audSvc) { ControllerContext = ctx };
        await cajasCtrl.RegistrarMovimiento(cajaId, new CrearMovimientoCajaRequestDto("EGRESO", "RETIRO", 200m, $"Retiro {tag}"));
        await cajasCtrl.Cerrar(cajaId, new CerrarCajaDto(100m)); // faltante intencional

        // Ajuste de crédito a cliente -> AJUSTE_CREDITO_CLIENTE
        var cliId = await cliRepo.CrearAsync(new CrearClienteDto($"Cli {tag}", "20999888771", null, null, null, 5000m));
        await cliRepo.AjustarSaldoAsync(cliId, adminId, "AJUSTE_DEBITO", 500m, "Cargo inicial");
        var cliCtrl = new ClientesController(cliRepo, audSvc) { ControllerContext = ctx };
        await cliCtrl.AjustarSaldo(cliId, new AjustarSaldoClienteRequestDto("AJUSTE_CREDITO", 300m, $"Perdon {tag}"));

        // Verificar que ResumenHoy cuenta todas las categorías nuevas
        var resumen = await audRepo.ObtenerResumenHoyAsync();
        Assert.True(resumen.BajasPrecio >= 1);
        Assert.True(resumen.AjustesStockNegativo >= 1);
        Assert.True(resumen.DescuentosAltos >= 1);
        Assert.True(resumen.Devoluciones >= 1);
        Assert.True(resumen.Anulaciones >= 1);
        Assert.True(resumen.EgresosCaja >= 1);
        Assert.True(resumen.DiferenciasArqueo >= 1);
        Assert.True(resumen.AjustesCreditoCliente >= 1);

        // Verificar filtro agrupado ANTIFRAUDE + búsqueda por usuario/tag
        var eventosAf = await audRepo.ListarAsync(limite: 50, accion: "ANTIFRAUDE", buscar: $"adm_{tag}");
        var acciones = eventosAf.Select(e => e.Accion).ToHashSet();
        Assert.Contains("BAJA_PRECIO_PRODUCTO", acciones);
        Assert.Contains("AJUSTE_STOCK_NEGATIVO", acciones);
        Assert.Contains("DESCUENTO_ALTO_VENTA", acciones);
        Assert.Contains("DEVOLUCION_VENTA", acciones);
        Assert.Contains("ANULAR_VENTA", acciones);
        Assert.Contains("EGRESO_CAJA_MANUAL", acciones);
        Assert.Contains("DIFERENCIA_ARQUEO_CAJA", acciones);
        Assert.Contains("AJUSTE_CREDITO_CLIENTE", acciones);
        Assert.All(eventosAf, e => Assert.Equal("10.0.0.77", e.Ip));
    }
}
