using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Npgsql;
using SupermercadoERP.Api.Hosting;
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
}
