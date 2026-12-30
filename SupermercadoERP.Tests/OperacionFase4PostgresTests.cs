using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermercadoERP.Api.Hosting;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;
using Xunit.Abstractions;

namespace SupermercadoERP.Tests;

public class OperacionFase4PostgresTests
{
    private readonly ITestOutputHelper _output;

    public OperacionFase4PostgresTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Backup_CopiaFueraDelServidor_VerificacionSha256_YRestauracionCompletaProbada()
    {
        await using var dbWrapper = new ScopedPostgresDb();
        await dbWrapper.Db.InitializeAsync();
        var cs = dbWrapper.Db.ConnectionString;

        var tempDataDir = Path.Combine(Path.GetTempPath(), $"safiepos_bk_srv_{Guid.NewGuid():N}");
        var externalDir = Path.Combine(Path.GetTempPath(), $"safiepos_bk_ext_{Guid.NewGuid():N}");
        var prevDataDir = Environment.GetEnvironmentVariable("SUPERMERCADO_DATA_DIR");

        try
        {
            Directory.CreateDirectory(tempDataDir);
            Directory.CreateDirectory(externalDir);
            Environment.SetEnvironmentVariable("SUPERMERCADO_DATA_DIR", tempDataDir);

            // 1. Configurar carpeta externa de copia en configuracion_operativa
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand(
                    "UPDATE public.configuracion_operativa SET backup_carpeta_externa = @ext WHERE id = 1;", conn);
                cmd.Parameters.AddWithValue("ext", externalDir);
                await cmd.ExecuteNonQueryAsync();
            }

            // 2. Poblar datos reales (usuario, producto, stock, cliente, caja y venta con vuelto)
            var auth = new AuthRepository(cs);
            var hash = BCrypt.Net.BCrypt.HashPassword("BackupTest1", workFactor: 4);
            var uid = (await auth.CrearUsuarioAsync("admin_bk", hash, "ADMIN", debeCambiarPassword: false))!.Value;
            var prodId = await CrearProductoConStockAsync(cs, "bk1", 1250m, 40m);
            var clienteRepo = new ClienteRepository(cs);
            var cliId = await clienteRepo.CrearAsync(new CrearClienteDto("Cliente Backup", "20999888776", null, null, null, 25000m));
            var cajaRepo = new CajaRepository(cs);
            var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, 77, 5000m));
            var ventaRepo = new VentaRepository(cs);
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 2m, 1250m, 800m, 21m)],
                [new RegistrarVentaPagoDto(1, 3000m, null), new RegistrarVentaPagoDto(6, 500m, null)],
                ClienteId: cliId));
            Assert.Equal(2500m, venta.Total);
            Assert.Equal(1000m, venta.Vuelto);

            // 3. Ejecutar backup automático + copia externa + verificación SHA-256
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = cs })
                .Build();
            var backupSvc = new BackupService(config);

            var (okBk, archivo, msgBk) = await backupSvc.EjecutarBackupAsync(retenerUltimos: 5);
            Assert.True(okBk, msgBk);
            Assert.Contains("Copiado y verificado fuera del servidor", msgBk);

            var localFile = Path.Combine(backupSvc.CarpetaBackups, archivo);
            var extFile = Path.Combine(externalDir, archivo);
            Assert.True(File.Exists(localFile));
            Assert.True(File.Exists(localFile + ".sha256"));
            Assert.True(File.Exists(extFile));
            Assert.True(File.Exists(extFile + ".sha256"));

            var estado = backupSvc.ObtenerEstado();
            Assert.True(estado.UltimoBackupOk);
            Assert.True(estado.CopiaExternaConfigurada);
            Assert.True(estado.UltimaCopiaExternaOk);
            Assert.Null(estado.ErrorCopiaExterna);

            var (validoLocal, detLocal) = backupSvc.VerificarBackup(archivo);
            Assert.True(validoLocal, detLocal);
            Assert.Contains("SHA-256", detLocal);

            // 4. Comprobar que la verificación detecta corrupción de 1 byte
            var corruptedFile = Path.Combine(tempDataDir, "corrupted.sql");
            File.Copy(extFile, corruptedFile, overwrite: true);
            File.Copy(extFile + ".sha256", corruptedFile + ".sha256", overwrite: true);
            await File.AppendAllTextAsync(corruptedFile, "\n-- byte alterado\n");
            var (validoCorr, detCorr) = BackupService.VerificarArchivoEnRuta(corruptedFile);
            Assert.False(validoCorr);
            Assert.Contains("INTEGRIDAD COMPROMETIDA", detCorr);

            // 5. Simular pérdida/destrucción de datos en el servidor (borrar ventas, modificar stock y borrar backup local)
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmdDel = new NpgsqlCommand("""
                    DELETE FROM movimientos_cuenta_corriente;
                    DELETE FROM pagos;
                    DELETE FROM venta_detalles;
                    DELETE FROM ventas;
                    UPDATE stock SET cantidad = 999 WHERE producto_id = @p;
                    UPDATE clientes SET saldo_actual = 0 WHERE id = @c;
                    """, conn);
                cmdDel.Parameters.AddWithValue("p", prodId);
                cmdDel.Parameters.AddWithValue("c", cliId);
                await cmdDel.ExecuteNonQueryAsync();
            }

            // Recuperar desde la copia FUERA del servidor (como en desastre de disco)
            File.Delete(localFile);
            File.Delete(localFile + ".sha256");
            File.Copy(extFile, localFile, overwrite: true);
            File.Copy(extFile + ".sha256", localFile + ".sha256", overwrite: true);

            // 6. Restaurar y verificar que TODOS los datos originales volvieron íntegros
            var (okRest, msgRest) = await backupSvc.RestaurarBackupAsync(archivo);
            Assert.True(okRest, msgRest);

            var ventaRestaurada = await ventaRepo.ObtenerPorIdAsync(venta.Id);
            Assert.NotNull(ventaRestaurada);
            Assert.Equal(2500m, ventaRestaurada!.Total);

            var clienteRestaurado = await clienteRepo.ObtenerPorIdAsync(cliId);
            Assert.NotNull(clienteRestaurado);
            Assert.Equal(500m, clienteRestaurado!.SaldoActual);

            var arqueoRestaurado = await cajaRepo.ObtenerArqueoAsync(cajaId);
            Assert.NotNull(arqueoRestaurado);
            Assert.Equal(7000m, arqueoRestaurado!.MontoEsperadoEfectivo); // 5000 inicial + 2000 efectivo neto (3000 - 1000 vuelto)

            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmdStk = new NpgsqlCommand("SELECT cantidad FROM stock WHERE sucursal_id = 1 AND producto_id = @p;", conn);
                cmdStk.Parameters.AddWithValue("p", prodId);
                Assert.Equal(38m, Convert.ToDecimal(await cmdStk.ExecuteScalarAsync()));
            }

            _output.WriteLine($"Backup + copia externa + SHA-256 + restauración verificados OK: {msgRest}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("SUPERMERCADO_DATA_DIR", prevDataDir);
            try { if (Directory.Exists(tempDataDir)) Directory.Delete(tempDataDir, true); } catch { }
            try { if (Directory.Exists(externalDir)) Directory.Delete(externalDir, true); } catch { }
        }
    }

    [Fact]
    public async Task PruebaDeCarga_10CajasSimultaneas_SobreApiHttpsRealYPostgreSqlReal()
    {
        const int cantidadCajas = 10;
        const int ventasPorCaja = 20; // 200 ventas concurrentes totales en 10 cajas

        await using var dbWrapper = new ScopedPostgresDb();
        await dbWrapper.Db.InitializeAsync();
        var cs = dbWrapper.Db.ConnectionString;

        var tempDir = Path.Combine(Path.GetTempPath(), $"safiepos_load_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        Process? apiProc = null;

        try
        {
            // 1. Generar certificado TLS autofirmado real para el servidor HTTPS
            var pfxPath = Path.Combine(tempDir, "server.pfx");
            var pfxPass = "CertPassLoad2026!";
            string sha256Thumbprint;
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=SafiePOS-LoadTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddIpAddress(IPAddress.Loopback);
                san.AddDnsName("localhost");
                req.CertificateExtensions.Add(san.Build());
                using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
                sha256Thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
                await File.WriteAllBytesAsync(pfxPath, cert.Export(X509ContentType.Pfx, pfxPass));
            }

            // 2. Preparar 10 cajeros, 5 productos compartidos con stock 1000 c/u y 1 cliente de Cuenta Corriente
            var authRepo = new AuthRepository(cs);
            var passHash = BCrypt.Net.BCrypt.HashPassword("Cajero2026", workFactor: 4);
            var cajeros = new List<(string User, string Pass, bool DebeCambiar)>();
            for (int i = 1; i <= cantidadCajas; i++)
            {
                var uname = $"caja_load_{i}";
                // El cajero #1 probará el flujo real de cambio obligatorio de contraseña por HTTPS
                var debeCambiar = i == 1;
                await authRepo.CrearUsuarioAsync(uname, passHash, "CAJERO", debeCambiarPassword: debeCambiar);
                cajeros.Add((uname, "Cajero2026", debeCambiar));
            }

            var productos = new List<(long Id, decimal Precio)>();
            for (int p = 1; p <= 5; p++)
            {
                var precio = 500m * p; // $500, $1000, $1500, $2000, $2500
                var pid = await CrearProductoConStockAsync(cs, $"load_p{p}", precio, stockInicial: 1000m);
                productos.Add((pid, precio));
            }

            var clienteRepo = new ClienteRepository(cs);
            var clienteId = await clienteRepo.CrearAsync(new CrearClienteDto(
                "Cliente Carga Cta Cte", "20444555667", null, null, null, 10_000_000m));

            // 3. Levantar SupermercadoERP.Api real escuchando HTTPS en puerto libre
            var httpsPort = ObtenerPuertoLibre();
            var apiUrl = $"https://127.0.0.1:{httpsPort}";
            var apiDll = typeof(SupermercadoERP.Api.Controllers.VentasController).Assembly.Location;
            var jwtKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"\"{apiDll}\"",
                WorkingDirectory = Path.GetDirectoryName(apiDll)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            psi.Environment["SUPERMERCADO_DATA_DIR"] = tempDir;
            psi.Environment["SUPERMERCADO_HTTPS_PORT"] = httpsPort.ToString();
            psi.Environment["SUPERMERCADO_CERT_PATH"] = pfxPath;
            psi.Environment["SUPERMERCADO_CERT_PASSWORD"] = pfxPass;
            psi.Environment["ConnectionStrings__DefaultConnection"] = cs;
            psi.Environment["Jwt__Key"] = jwtKey;
            psi.Environment["Jwt__Issuer"] = "SupermercadoERP";
            psi.Environment["Jwt__Audience"] = "SupermercadoERP.Clientes";

            apiProc = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar la API.");
            var stderrBuf = new ConcurrentQueue<string>();
            apiProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderrBuf.Enqueue(e.Data); };
            apiProc.BeginErrorReadLine();

            // Esperar a que responda /api/v1/health usando IpcTransport con pinning SHA-256
            using (var probeHttp = IpcTransport.CrearHttpClient(apiUrl, TimeSpan.FromSeconds(3), serverCertThumbprint: sha256Thumbprint))
            {
                var listo = false;
                for (int intento = 0; intento < 60; intento++)
                {
                    if (apiProc.HasExited)
                        throw new InvalidOperationException($"La API terminó inesperadamente ({apiProc.ExitCode}): {string.Join('\n', stderrBuf)}");
                    try
                    {
                        using var r = await probeHttp.GetAsync("/api/v1/health");
                        if (r.IsSuccessStatusCode) { listo = true; break; }
                    }
                    catch { }
                    await Task.Delay(250);
                }
                Assert.True(listo, $"La API HTTPS no respondió en {apiUrl}. stderr: {string.Join('\n', stderrBuf)}");
            }

            // Verificar que SIN huella TLS el cliente rechaza el certificado autofirmado
            using (var untrustedHttp = IpcTransport.CrearHttpClient(apiUrl, TimeSpan.FromSeconds(3)))
            {
                await Assert.ThrowsAnyAsync<HttpRequestException>(() => untrustedHttp.GetAsync("/api/v1/health"));
            }

            // 4. Iniciar sesión y abrir las 10 cajas en paralelo
            var unidadesEsperadasPorProd = new ConcurrentDictionary<long, decimal>();
            foreach (var (pid, _) in productos) unidadesEsperadasPorProd[pid] = 0m;
            long fiadoTotalCentavos = 0;

            var latenciasMs = new ConcurrentBag<double>();
            var errores = new ConcurrentBag<string>();
            var cronoTotal = Stopwatch.StartNew();

            var tareasCajas = Enumerable.Range(0, cantidadCajas).Select(async idx =>
            {
                short nroCaja = (short)(idx + 1);
                var (user, pass, debeCambiar) = cajeros[idx];
                var client = new ApiService(apiUrl, sha256Thumbprint);

                var login = await client.LoginAsync(user, pass);
                if (login is null)
                {
                    errores.Add($"Caja {nroCaja}: fallo login ({client.UltimoErrorLogin})");
                    return;
                }

                if (debeCambiar)
                {
                    Assert.True(login.DebeCambiarPassword);
                    var (okPwd, errPwd) = await client.CambiarMiPasswordAsync(pass, "NuevaClave2026");
                    if (!okPwd)
                    {
                        errores.Add($"Caja {nroCaja}: fallo cambio obligatorio de password ({errPwd})");
                        return;
                    }
                }

                var (okAbrir, cajaId, errAbrir) = await client.AbrirCajaAsync(new AbrirCajaRequest(1, nroCaja, login.UsuarioId, 10000m));
                if (!okAbrir || !cajaId.HasValue)
                {
                    errores.Add($"Caja {nroCaja}: fallo abrir caja ({errAbrir})");
                    return;
                }

                decimal efectivoNetoEsperadoCaja = 0m;

                for (int v = 0; v < ventasPorCaja; v++)
                {
                    var prodA = productos[(idx + v) % productos.Count];
                    var prodB = productos[(idx + v + 2) % productos.Count];
                    var cantA = 1m + (v % 3); // 1, 2 o 3 unidades
                    var cantB = 1m;
                    var totalVenta = (cantA * prodA.Precio) + (cantB * prodB.Precio);

                    List<VentaPagoRequest> pagos;
                    long? cliVenta = null;
                    decimal efectivoNetoEstaVenta;

                    switch (v % 4)
                    {
                        case 0: // Efectivo con vuelto ($1000 extra)
                            pagos = [new VentaPagoRequest(1, totalVenta + 1000m, null)];
                            efectivoNetoEstaVenta = totalVenta;
                            break;
                        case 1: // Combinado Débito ($500) + Efectivo con vuelto ($500 extra)
                            var efecRestante = totalVenta - 500m;
                            pagos = [new VentaPagoRequest(2, 500m, null), new VentaPagoRequest(1, efecRestante + 500m, null)];
                            efectivoNetoEstaVenta = efecRestante;
                            break;
                        case 2: // QR exacto
                            pagos = [new VentaPagoRequest(4, totalVenta, null)];
                            efectivoNetoEstaVenta = 0m;
                            break;
                        default: // Cuenta corriente ($500) + Efectivo exacto
                            var efecCc = totalVenta - 500m;
                            pagos = [new VentaPagoRequest(6, 500m, null), new VentaPagoRequest(1, efecCc, null)];
                            cliVenta = clienteId;
                            efectivoNetoEstaVenta = efecCc;
                            break;
                    }

                    var sw = Stopwatch.StartNew();
                    var (okVenta, resVenta, errVenta, _) = await client.RegistrarVentaConEstadoRedAsync(new RegistrarVentaRequest(
                        SucursalId: 1,
                        CajaId: cajaId.Value,
                        UsuarioId: login.UsuarioId,
                        IdempotencyKey: Guid.NewGuid(),
                        Descuento: 0m,
                        Items:
                        [
                            new VentaItemRequest(prodA.Id, cantA, prodA.Precio, prodA.Precio * 0.6m, 21m, 0m),
                            new VentaItemRequest(prodB.Id, cantB, prodB.Precio, prodB.Precio * 0.6m, 21m, 0m)
                        ],
                        Pagos: pagos,
                        ClienteId: cliVenta
                    ));
                    sw.Stop();
                    latenciasMs.Add(sw.Elapsed.TotalMilliseconds);

                    if (!okVenta || resVenta is null)
                    {
                        errores.Add($"Caja {nroCaja} venta #{v}: {errVenta}");
                        continue;
                    }

                    efectivoNetoEsperadoCaja += efectivoNetoEstaVenta;
                    unidadesEsperadasPorProd.AddOrUpdate(prodA.Id, cantA, (_, cur) => cur + cantA);
                    unidadesEsperadasPorProd.AddOrUpdate(prodB.Id, cantB, (_, cur) => cur + cantB);
                    if (cliVenta.HasValue)
                        Interlocked.Add(ref fiadoTotalCentavos, 50000L);
                }

                // Cerrar la caja contando el efectivo neto exacto esperado (sin vuelto sumado de más)
                var esperadoFinal = 10000m + efectivoNetoEsperadoCaja;
                var (okCerrar, resCerrar, errCerrar) = await client.CerrarCajaAsync(cajaId.Value, new CerrarCajaRequest(esperadoFinal));
                if (!okCerrar || resCerrar is null)
                {
                    errores.Add($"Caja {nroCaja}: fallo cierre ({errCerrar})");
                }
                else if (resCerrar.Diferencia != 0m)
                {
                    errores.Add($"Caja {nroCaja}: diferencia de arqueo inesperada ${resCerrar.Diferencia:N2} (esperado {resCerrar.MontoEsperado:N2}, contado {esperadoFinal:N2})");
                }
            });

            await Task.WhenAll(tareasCajas);
            cronoTotal.Stop();

            Assert.Empty(errores);

            var ordenadas = latenciasMs.OrderBy(x => x).ToArray();
            Assert.Equal(cantidadCajas * ventasPorCaja, ordenadas.Length);
            double Percentil(double p) => ordenadas[Math.Min(ordenadas.Length - 1, (int)Math.Ceiling(p * ordenadas.Length) - 1)];

            var throughput = ordenadas.Length / Math.Max(0.001, cronoTotal.Elapsed.TotalSeconds);
            _output.WriteLine(
                $"CARGA 10 CAJAS HTTPS+PG: {ordenadas.Length} ventas en {cronoTotal.Elapsed.TotalSeconds:0.00}s " +
                $"({throughput:0.0} ventas/s) | p50={Percentil(0.50):0.0}ms p95={Percentil(0.95):0.0}ms p99={Percentil(0.99):0.0}ms max={ordenadas[^1]:0.0}ms");

            // 5. Verificar consistencia exacta final en PostgreSQL
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync();

            await using (var cmdCnt = new NpgsqlCommand("SELECT COUNT(*), COALESCE(SUM(total), 0) FROM ventas WHERE estado = 'COMPLETADA';", conn))
            await using (var r = await cmdCnt.ExecuteReaderAsync())
            {
                await r.ReadAsync();
                Assert.Equal(cantidadCajas * ventasPorCaja, r.GetInt64(0));
                var totalVentas = r.GetDecimal(1);

                await r.CloseAsync();
                await using var cmdPag = new NpgsqlCommand("SELECT COALESCE(SUM(monto), 0) FROM pagos;", conn);
                var totalPagos = Convert.ToDecimal(await cmdPag.ExecuteScalarAsync());
                Assert.Equal(totalVentas, totalPagos); // Nunca se sumó el vuelto de más en pagos!
            }

            foreach (var (pid, _) in productos)
            {
                await using var cmdStk = new NpgsqlCommand("SELECT cantidad FROM stock WHERE sucursal_id = 1 AND producto_id = @p;", conn);
                cmdStk.Parameters.AddWithValue("p", pid);
                var stockActual = Convert.ToDecimal(await cmdStk.ExecuteScalarAsync());
                Assert.Equal(1000m - unidadesEsperadasPorProd[pid], stockActual);
            }

            var cliFinal = await clienteRepo.ObtenerPorIdAsync(clienteId);
            Assert.NotNull(cliFinal);
            Assert.Equal(fiadoTotalCentavos / 100m, cliFinal!.SaldoActual);
        }
        finally
        {
            if (apiProc is { HasExited: false })
            {
                try { apiProc.Kill(entireProcessTree: true); } catch { }
                apiProc.WaitForExit(5000);
            }
            apiProc?.Dispose();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static async Task<long> CrearProductoConStockAsync(string cs, string prefijo, decimal precioVenta, decimal stockInicial)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();

        await using var cmdCat = new NpgsqlCommand("INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
        cmdCat.Parameters.AddWithValue("n", $"Cat_{prefijo}_{Guid.NewGuid():N}"[..24]);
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

        await using var cmdStock = new NpgsqlCommand("INSERT INTO stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, @cant);", conn);
        cmdStock.Parameters.AddWithValue("p", prodId);
        cmdStock.Parameters.AddWithValue("cant", stockInicial);
        await cmdStock.ExecuteNonQueryAsync();

        return prodId;
    }

    private static int ObtenerPuertoLibre()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class ScopedPostgresDb : IAsyncDisposable
    {
        public PostgresTestDatabase Db { get; } = new();
        public ValueTask DisposeAsync() => new(Db.DisposeAsync());
    }
}
