using System.Net;
using System.Net.Security;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermercadoERP.Api.Controllers;
using SupermercadoERP.Api.Hosting;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class MulticajaFase2UnitTests
{
    [Fact]
    public void IpcTransport_ValidarCertificadoServidor_ValidaHuellaSha256EnTiempoConstante()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=SafiePOS-Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var sha256 = cert.GetCertHashString(HashAlgorithmName.SHA256);

        // Si el SO ya confía (SslPolicyErrors.None) se acepta
        Assert.True(IpcTransport.ValidarCertificadoServidor(cert, SslPolicyErrors.None, null));

        // Autofirmado sin huella -> rechazado
        Assert.False(IpcTransport.ValidarCertificadoServidor(cert, SslPolicyErrors.RemoteCertificateChainErrors, null));
        Assert.False(IpcTransport.ValidarCertificadoServidor(cert, SslPolicyErrors.RemoteCertificateChainErrors, "huella_corta"));

        // Con huella exacta (incluso con dos puntos/minúsculas) -> aceptado
        var conSeparadores = string.Join(":", Enumerable.Range(0, sha256.Length / 2).Select(i => sha256.Substring(i * 2, 2))).ToLowerInvariant();
        Assert.True(IpcTransport.ValidarCertificadoServidor(cert, SslPolicyErrors.RemoteCertificateChainErrors, conSeparadores));

        // Con huella alterada -> rechazado
        var alterada = (sha256[0] == 'A' ? 'B' : 'A') + sha256[1..];
        Assert.False(IpcTransport.ValidarCertificadoServidor(cert, SslPolicyErrors.RemoteCertificateChainErrors, alterada));
    }

    [Fact]
    public void PosStatePersistenceService_PersisteYRecuperaIdempotencyKeyYPagosCombinados()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"pos_state_test_{Guid.NewGuid():N}.json");
        try
        {
            var key = Guid.NewGuid();
            var estado = new PosEstadoPersistido(
                UltimoNumeroTicketEspera: 2,
                CarritoActivo: [new PosItemPersistido(10, "Yerba 1kg", 4500m, 3200m, 21m, 2m, "0")],
                DescuentoTexto: "0",
                TipoDescuento: "$",
                ClienteId: null,
                TicketsEnEspera: [],
                VentaIdempotencyKey: key,
                CobroPendienteReintento: true,
                PagosCombinados: [new PagoPosPersistido(1, "EFECTIVO", 5000m, null, null), new PagoPosPersistido(2, "DEBITO", 4000m, null, null)],
                MontoRecibidoTexto: "5000"
            );

            PosStatePersistenceService.Guardar(estado, tempFile);
            var cargado = PosStatePersistenceService.Cargar(tempFile);

            Assert.NotNull(cargado);
            Assert.Equal(key, cargado!.VentaIdempotencyKey);
            Assert.True(cargado.CobroPendienteReintento);
            Assert.NotNull(cargado.PagosCombinados);
            Assert.Equal(2, cargado.PagosCombinados!.Count);
            Assert.Equal("5000", cargado.MontoRecibidoTexto);
        }
        finally
        {
            PosStatePersistenceService.Limpiar(tempFile);
        }
    }

    [Fact]
    public void ServerPaths_RespetaSupermercadoDataDir()
    {
        var customDir = Path.Combine(Path.GetTempPath(), $"safiepos_paths_{Guid.NewGuid():N}");
        var prev = Environment.GetEnvironmentVariable("SUPERMERCADO_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("SUPERMERCADO_DATA_DIR", customDir);
            Assert.Equal(customDir, ServerPaths.ConfigDir);
            Assert.Equal(Path.Combine(customDir, "server.json"), ServerPaths.ServerConfigFile);
            Assert.Equal(Path.Combine(customDir, "logs"), ServerPaths.LogsDir);
            Assert.Equal(Path.Combine(customDir, "backups"), ServerPaths.BackupsDir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SUPERMERCADO_DATA_DIR", prev);
        }
    }
}

public class MulticajaFase2PostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public MulticajaFase2PostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private async Task<(long UsuarioA, long UsuarioB, long ProductoId)> PrepararEscenarioAsync(string prefijo)
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        var uA = (await auth.CrearUsuarioAsync($"{prefijo}_cajeroA", hash, "CAJERO", debeCambiarPassword: true))!.Value;
        var uB = (await auth.CrearUsuarioAsync($"{prefijo}_cajeroB", hash, "CAJERO", debeCambiarPassword: false))!.Value;

        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();

        await using var cmdCat = new NpgsqlCommand(
            "INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
        cmdCat.Parameters.AddWithValue("n", $"Cat_{prefijo}");
        var catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());

        await using var cmdProd = new NpgsqlCommand("""
            INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                   es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
            VALUES (@cat, @ci, @cb, @desc, 'UN', FALSE, 21.00, 500, 1000, 1, TRUE, 500)
            RETURNING id;
            """, conn);
        cmdProd.Parameters.AddWithValue("cat", catId);
        cmdProd.Parameters.AddWithValue("ci", $"INT_{prefijo}");
        cmdProd.Parameters.AddWithValue("cb", $"779{Random.Shared.Next(100000000, 999999999)}");
        cmdProd.Parameters.AddWithValue("desc", $"Prod {prefijo}");
        var prodId = Convert.ToInt64(await cmdProd.ExecuteScalarAsync());

        await using var cmdStock = new NpgsqlCommand(
            "INSERT INTO stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, 100);", conn);
        cmdStock.Parameters.AddWithValue("p", prodId);
        await cmdStock.ExecuteNonQueryAsync();

        return (uA, uB, prodId);
    }

    [Fact]
    public async Task BaseDeDatos_ImpideAbrirMismoNumeroCajaDosVecesEnMismaSucursal()
    {
        var (uA, uB, _) = await PrepararEscenarioAsync($"dup_{Guid.NewGuid():N}"[..12]);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        short nroCaja = (short)Random.Shared.Next(200, 900);

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uA, nroCaja, 5000m));
        Assert.True(cajaId > 0);

        // Otro cajero intentando abrir el MISMO numero_caja en la misma sucursal debe fallar por índice único 23505
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            cajaRepo.AbrirAsync(new AbrirCajaDto(1, uB, nroCaja, 5000m)));
        Assert.Equal("23505", ex.SqlState);
        Assert.Equal("ux_cajas_terminal_abierta", ex.ConstraintName);

        // Al cerrar la caja, sí se puede volver a abrir
        await cajaRepo.CerrarAsync(cajaId, 5000m);
        var nuevaCajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uB, nroCaja, 3000m));
        Assert.True(nuevaCajaId > cajaId);
    }

    [Fact]
    public async Task Cajero_NoPuedeRegistrarVentasEnCajaDeOtroCajero()
    {
        var (uA, uB, prodId) = await PrepararEscenarioAsync($"own_{Guid.NewGuid():N}"[..12]);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        short nroCaja = (short)Random.Shared.Next(1000, 1900);

        var cajaA = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uA, nroCaja, 1000m));

        var ventaIntrusa = new RegistrarVentaDto(
            SucursalId: 1,
            CajaId: cajaA,
            UsuarioId: uB, // Cajero B intenta vender en la caja de Cajero A
            IdempotencyKey: Guid.NewGuid(),
            Descuento: 0m,
            Items: [new RegistrarVentaItemDto(prodId, 1m, 1000m, 500m, 21m, 0m)],
            Pagos: [new RegistrarVentaPagoDto(1, 1000m, null)]
        );

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            ventaRepo.RegistrarVentaAsync(ventaIntrusa));

        // El dueño real (Cajero A) sí puede vender
        var ventaValida = ventaIntrusa with { UsuarioId = uA, IdempotencyKey = Guid.NewGuid() };
        var res = await ventaRepo.RegistrarVentaAsync(ventaValida);
        Assert.True(res.Id > 0);
        Assert.Equal(1000m, res.Total);
    }

    [Fact]
    public async Task IdempotencyKey_ReintentoDeMismaVentaNoDuplicaNiDescuentaStockDosVeces()
    {
        var (uA, _, prodId) = await PrepararEscenarioAsync($"idm_{Guid.NewGuid():N}"[..12]);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        short nroCaja = (short)Random.Shared.Next(2000, 2900);

        var cajaA = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uA, nroCaja, 1000m));
        var idemKey = Guid.NewGuid();

        var dto = new RegistrarVentaDto(
            SucursalId: 1,
            CajaId: cajaA,
            UsuarioId: uA,
            IdempotencyKey: idemKey,
            Descuento: 0m,
            Items: [new RegistrarVentaItemDto(prodId, 3m, 1000m, 500m, 21m, 0m)],
            Pagos: [new RegistrarVentaPagoDto(1, 3000m, null)]
        );

        var res1 = await ventaRepo.RegistrarVentaAsync(dto);
        var res2 = await ventaRepo.RegistrarVentaAsync(dto); // Reintento tras corte de red

        Assert.Equal(res1.Id, res2.Id);
        Assert.Equal(res1.Total, res2.Total);

        // El stock inicial era 100 y se vendieron 3 unidades una sola vez -> debe quedar exactamente 97
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT cantidad FROM stock WHERE sucursal_id = 1 AND producto_id = @p;", conn);
        cmd.Parameters.AddWithValue("p", prodId);
        Assert.Equal(97m, Convert.ToDecimal(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task AuthRepository_SoportaBanderaDebeCambiarPassword()
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var uname = $"pwdflag_{Guid.NewGuid():N}"[..16];
        var hash1 = BCrypt.Net.BCrypt.HashPassword("Temporal1", workFactor: 4);

        var uid = (await auth.CrearUsuarioAsync(uname, hash1, "CAJERO", debeCambiarPassword: true))!.Value;
        var u1 = await auth.ObtenerPorUsernameAsync(uname);
        Assert.NotNull(u1);
        Assert.True(u1!.DebeCambiarPassword);

        var hash2 = BCrypt.Net.BCrypt.HashPassword("NuevaClave2", workFactor: 4);
        await auth.ActualizarPasswordHashAsync(uid, hash2, debeCambiarPassword: false);

        var u2 = await auth.ObtenerPorIdAsync(uid);
        Assert.NotNull(u2);
        Assert.False(u2!.DebeCambiarPassword);
    }

    [Fact]
    public async Task PinSupervisor_IndividualSinDuplicados_YAuditoriaCompletaConCajaEIp()
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var pwdHash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);

        var adminId = (await auth.CrearUsuarioAsync($"adm_{suffix}", pwdHash, "ADMIN", debeCambiarPassword: false))!.Value;
        var sup1Id = (await auth.CrearUsuarioAsync($"sup1_{suffix}", pwdHash, "SUPERVISOR", debeCambiarPassword: false))!.Value;
        var sup2Id = (await auth.CrearUsuarioAsync($"sup2_{suffix}", pwdHash, "SUPERVISOR", debeCambiarPassword: false))!.Value;
        var cajeroId = (await auth.CrearUsuarioAsync($"caj_{suffix}", pwdHash, "CAJERO", debeCambiarPassword: false))!.Value;

        await using var dataSource = NpgsqlDataSource.Create(_db.ConnectionString);
        var segRepo = new SeguridadRepository(dataSource);
        var audRepo = new AuditoriaRepository(dataSource);
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
            .Build();
        var audSvc = new AuditoriaService(cfg);
        var tokenSvc = new SupervisorTokenService();

        SeguridadController CrearController(long uid, string uname, string rol, string ip = "192.168.1.44")
        {
            var ctrl = new SeguridadController(segRepo, audSvc, tokenSvc);
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, uid.ToString()),
                new Claim(ClaimTypes.Name, uname),
                new Claim(ClaimTypes.Role, rol)
            ], "Test");
            var httpCtx = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
            httpCtx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            ctrl.ControllerContext = new ControllerContext { HttpContext = httpCtx };
            return ctrl;
        }

        // 1. ADMIN configura su propio PIN y asigna PIN a sup1
        var ctrlAdmin = CrearController(adminId, $"adm_{suffix}", "ADMIN", "192.168.1.10");
        Assert.IsType<OkObjectResult>(await ctrlAdmin.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("1111")));
        Assert.IsType<OkObjectResult>(await ctrlAdmin.ConfigurarPinDeUsuario(sup1Id, new SeguridadController.ConfigurarPinRequest("2222")));

        // 2. ADMIN NO puede asignar PIN a un CAJERO
        Assert.IsType<BadRequestObjectResult>(await ctrlAdmin.ConfigurarPinDeUsuario(cajeroId, new SeguridadController.ConfigurarPinRequest("4444")));

        // 3. sup2 NO puede usar el mismo PIN (2222) que ya pertenece a sup1 -> 409 Conflict
        var ctrlSup2 = CrearController(sup2Id, $"sup2_{suffix}", "SUPERVISOR", "192.168.1.22");
        Assert.IsType<ConflictObjectResult>(await ctrlSup2.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("2222")));
        // Con PIN único sí puede
        Assert.IsType<OkObjectResult>(await ctrlSup2.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("3333")));

        // 4. ObtenerUsuariosAsync refleja correctamente TienePinSupervisor
        var lista = await auth.ObtenerUsuariosAsync();
        Assert.True(lista.Single(u => u.Id == adminId).TienePinSupervisor);
        Assert.True(lista.Single(u => u.Id == sup1Id).TienePinSupervisor);
        Assert.True(lista.Single(u => u.Id == sup2Id).TienePinSupervisor);
        Assert.False(lista.Single(u => u.Id == cajeroId).TienePinSupervisor);

        // 5. Cajero autoriza con PIN de sup1 desde Caja 4 -> audita supervisor, cajero, operación, caja e IP
        var ctrlCajero = CrearController(cajeroId, $"caj_{suffix}", "CAJERO", "192.168.1.44");
        var resOk = await ctrlCajero.AutorizarSupervisor(new SeguridadController.ValidarPinRequest(
            Pin: "2222",
            Motivo: "Descuento manual 25%",
            TerminalNombre: "Caja 4",
            NumeroCaja: 4,
            CajaId: 77));
        Assert.IsType<OkObjectResult>(resOk);

        // 6. Cajero intenta PIN inválido -> audita PIN_SUPERVISOR_FALLIDO con cajero, caja e IP
        var resFail = await ctrlCajero.AutorizarSupervisor(new SeguridadController.ValidarPinRequest(
            Pin: "9999",
            Motivo: "Anulación de ítem",
            TerminalNombre: "Caja 4",
            NumeroCaja: 4,
            CajaId: 77));
        Assert.IsType<UnauthorizedObjectResult>(resFail);

        var eventosOk = await audRepo.ListarAsync(limite: 20, accion: "AUTORIZACION_SUPERVISOR");
        var evOk = eventosOk.First(e => e.Usuario == $"sup1_{suffix}");
        Assert.Equal("Caja 4 (Caja #4)", evOk.Terminal);
        Assert.Equal("caja:77", evOk.EntidadId);
        Assert.Equal("192.168.1.44", evOk.Ip);
        Assert.Contains($"sup1_{suffix}", evOk.Detalle);
        Assert.Contains($"caj_{suffix}", evOk.Detalle);
        Assert.Contains("Descuento manual 25%", evOk.Detalle);

        var eventosFail = await audRepo.ListarAsync(limite: 20, accion: "PIN_SUPERVISOR_FALLIDO");
        var evFail = eventosFail.First(e => e.Usuario == $"caj_{suffix}");
        Assert.Equal("Caja 4 (Caja #4)", evFail.Terminal);
        Assert.Equal("caja:77", evFail.EntidadId);
        Assert.Equal("192.168.1.44", evFail.Ip);
        Assert.Contains("Anulación de ítem", evFail.Detalle);
    }

    [Fact]
    public async Task PinSupervisor_InactivoBloqueaDuplicado_YDegradarACajeroLimpiaPin()
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var pwdHash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);

        var sup1Id = (await auth.CrearUsuarioAsync($"supA_{suffix}", pwdHash, "SUPERVISOR", debeCambiarPassword: false))!.Value;
        var sup2Id = (await auth.CrearUsuarioAsync($"supB_{suffix}", pwdHash, "SUPERVISOR", debeCambiarPassword: false))!.Value;
        var cajeroId = (await auth.CrearUsuarioAsync($"cajB_{suffix}", pwdHash, "CAJERO", debeCambiarPassword: false))!.Value;

        await using var dataSource = NpgsqlDataSource.Create(_db.ConnectionString);
        var segRepo = new SeguridadRepository(dataSource);
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
            .Build();
        var audSvc = new AuditoriaService(cfg);
        var tokenSvc = new SupervisorTokenService();

        SeguridadController CrearController(long uid, string uname, string rol)
        {
            var ctrl = new SeguridadController(segRepo, audSvc, tokenSvc);
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, uid.ToString()),
                new Claim(ClaimTypes.Name, uname),
                new Claim(ClaimTypes.Role, rol)
            ], "Test");
            var httpCtx = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
            httpCtx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.50");
            ctrl.ControllerContext = new ControllerContext { HttpContext = httpCtx };
            return ctrl;
        }

        var ctrlSup1 = CrearController(sup1Id, $"supA_{suffix}", "SUPERVISOR");
        var ctrlSup2 = CrearController(sup2Id, $"supB_{suffix}", "SUPERVISOR");
        var ctrlCajero = CrearController(cajeroId, $"cajB_{suffix}", "CAJERO");

        // sup1 configura PIN único
        Assert.IsType<OkObjectResult>(await ctrlSup1.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("5678")));

        // Desactivar sup1: ya NO puede autorizar, pero su PIN sigue reservado para evitar colisión al reactivar
        Assert.True(await auth.ActualizarUsuarioAsync(sup1Id, "SUPERVISOR", activo: false));
        Assert.IsType<UnauthorizedObjectResult>(await ctrlCajero.AutorizarSupervisor(
            new SeguridadController.ValidarPinRequest("5678", "Descuento", "Caja 2", 2, 10)));
        Assert.IsType<ConflictObjectResult>(await ctrlSup2.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("5678")));

        // Degradar sup1 a CAJERO: limpia pin_supervisor_hash y libera el PIN
        Assert.True(await auth.ActualizarUsuarioAsync(sup1Id, "CAJERO", activo: true));
        var lista = await auth.ObtenerUsuariosAsync();
        Assert.False(lista.Single(u => u.Id == sup1Id).TienePinSupervisor);

        // Ahora sup2 sí puede tomar ese PIN
        Assert.IsType<OkObjectResult>(await ctrlSup2.ConfigurarPin(new SeguridadController.ConfigurarPinRequest("5678")));
    }
}
