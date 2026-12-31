using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermercadoERP.Api.Controllers;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class ProduccionYCatalogoMasivoPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public ProduccionYCatalogoMasivoPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private sealed class FakeArcaDiagTransport : IAfipSoapTransport
    {
        public long UltimoAutorizado { get; set; } = 42;

        public Task<string> EnviarSoapAsync(string url, string soapAction, string soapXml, CancellationToken ct = default)
        {
            if (url.Contains("LoginCms", StringComparison.OrdinalIgnoreCase))
            {
                var exp = DateTimeOffset.UtcNow.AddHours(8).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var inner = $"<loginTicketResponse><header><expirationTime>{exp}</expirationTime></header><credentials><token>TK_DIAG</token><sign>SG_DIAG</sign></credentials></loginTicketResponse>";
                var escaped = System.Security.SecurityElement.Escape(inner);
                return Task.FromResult($"""
                    <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/">
                      <soapenv:Body>
                        <loginCmsResponse><loginCmsReturn>{escaped}</loginCmsReturn></loginCmsResponse>
                      </soapenv:Body>
                    </soapenv:Envelope>
                    """);
            }

            if (soapAction.EndsWith("FECompUltimoAutorizado", StringComparison.Ordinal))
            {
                return Task.FromResult($"""
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECompUltimoAutorizadoResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECompUltimoAutorizadoResult><CbteNro>{UltimoAutorizado}</CbteNro></FECompUltimoAutorizadoResult>
                        </FECompUltimoAutorizadoResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """);
            }

            throw new NotSupportedException($"SOAP no soportado: {soapAction}");
        }
    }

    private static string CrearPfxTemporal(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter, string password)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(notBefore, notAfter);
        var pfxBytes = cert.Export(X509ContentType.Pfx, password);
        var path = Path.Combine(Path.GetTempPath(), $"safiepos_test_{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, pfxBytes);
        return path;
    }

    [Fact]
    public async Task CatalogoMasivo_10000Productos_EscaneoCodigoPrincipalYAlternativoRapidoYVentaOk()
    {
        var tag = $"m10k_{Guid.NewGuid():N}"[..10];
        long catId;
        long prod9500Id;
        string eanPrincipal = $"7798800009500";
        string eanAlternativo = $"7798899999500";

        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var cmdCat = new NpgsqlCommand("INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn))
            {
                cmdCat.Parameters.AddWithValue("n", $"Cat_{tag}");
                catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());
            }

            // Insertar 10.000 productos reales de una sola vez
            await using (var cmdBulk = new NpgsqlCommand("""
                INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                       es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
                SELECT @cat,
                       @tag || '_' || g::text,
                       '77988' || LPAD(g::text, 8, '0'),
                       'Producto Masivo ' || @tag || ' #' || g::text,
                       'UN',
                       FALSE,
                       21.00,
                       500.00,
                       1000.00,
                       5,
                       TRUE,
                       500.00
                FROM generate_series(1, 10000) AS g;
                """, conn))
            {
                cmdBulk.Parameters.AddWithValue("cat", catId);
                cmdBulk.Parameters.AddWithValue("tag", tag);
                var inserted = await cmdBulk.ExecuteNonQueryAsync();
                Assert.Equal(10000, inserted);
            }

            await using (var cmdId = new NpgsqlCommand("SELECT id FROM productos WHERE codigo_barras = @cb LIMIT 1;", conn))
            {
                cmdId.Parameters.AddWithValue("cb", eanPrincipal);
                prod9500Id = Convert.ToInt64(await cmdId.ExecuteScalarAsync());
            }

            await using (var cmdAlt = new NpgsqlCommand(
                "INSERT INTO producto_codigos_alternativos (producto_id, codigo_barras) VALUES (@pid, @cb);", conn))
            {
                cmdAlt.Parameters.AddWithValue("pid", prod9500Id);
                cmdAlt.Parameters.AddWithValue("cb", eanAlternativo);
                await cmdAlt.ExecuteNonQueryAsync();
            }

            await using (var cmdStock = new NpgsqlCommand(
                "INSERT INTO stock (sucursal_id, producto_id, cantidad) VALUES (1, @pid, 25);", conn))
            {
                cmdStock.Parameters.AddWithValue("pid", prod9500Id);
                await cmdStock.ExecuteNonQueryAsync();
            }

            await using var cmdAnalyze = new NpgsqlCommand("ANALYZE public.productos; ANALYZE public.producto_codigos_alternativos;", conn);
            await cmdAnalyze.ExecuteNonQueryAsync();
        }

        var prodRepo = new ProductoRepository(_db.ConnectionString);

        // Warmup + medir 50 escaneos sobre catálogo de 10.000+ productos
        var pWarm = await prodRepo.ObtenerPorCodigoBarrasAsync(eanPrincipal);
        Assert.NotNull(pWarm);
        Assert.Equal(prod9500Id, pWarm!.Id);

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 25; i++)
        {
            var p1 = await prodRepo.ObtenerPorCodigoBarrasAsync(eanPrincipal);
            Assert.NotNull(p1);
            Assert.Equal(prod9500Id, p1!.Id);

            var p2 = await prodRepo.ObtenerPorCodigoBarrasAsync(eanAlternativo);
            Assert.NotNull(p2);
            Assert.Equal(prod9500Id, p2!.Id);
        }
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 3000, $"50 escaneos sobre 10.000 productos tardaron demasiado: {sw.ElapsedMilliseconds} ms");

        // Cobrar una venta real sobre el producto #9500
        var auth = new AuthRepository(_db.ConnectionString);
        var uid = (await auth.CrearUsuarioAsync($"{tag}_caj", BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", 4), "CAJERO", false))!.Value;
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(8500, 8700), 1000m));
        try
        {
            var v = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prod9500Id, 2m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 2000m, null)]));
            Assert.Equal(2000m, v.Total);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 3000m);
        }
    }

    [Fact]
    public async Task ProbarConfiguracionArca_ValidaCertificadoPfxVigenteVencidoPasswordInvalidaYWsfeOk()
    {
        var pwdOk = "ClavePfx2026!";
        var pfxValido = CrearPfxTemporal("CN=Supermercado Real Test", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(180), pwdOk);
        var pfxVencido = CrearPfxTemporal("CN=Certificado Vencido", DateTimeOffset.UtcNow.AddDays(-400), DateTimeOffset.UtcNow.AddDays(-5), pwdOk);

        try
        {
            // 1. Inspección unitaria del .pfx
            var infoInexistente = AfipService.InspeccionarCertificadoPfx("/ruta/que/no/existe.pfx", pwdOk);
            Assert.False(infoInexistente.Existe);
            Assert.False(infoInexistente.Valido);

            var infoBadPwd = AfipService.InspeccionarCertificadoPfx(pfxValido, "PasswordEquivocada");
            Assert.True(infoBadPwd.Existe);
            Assert.False(infoBadPwd.Valido);

            var infoVencido = AfipService.InspeccionarCertificadoPfx(pfxVencido, pwdOk);
            Assert.True(infoVencido.Existe);
            Assert.False(infoVencido.Valido);
            Assert.Contains("VENCIDO", infoVencido.Detalle, StringComparison.OrdinalIgnoreCase);

            var infoValido = AfipService.InspeccionarCertificadoPfx(pfxValido, pwdOk);
            Assert.True(infoValido.Existe);
            Assert.True(infoValido.Valido);
            Assert.True(infoValido.DiasParaVencer >= 170);

            // 2. Prueba end-to-end en HOMOLOGACION (WSAA + FECompUltimoAutorizado)
            var protector = new SecretProtector(new EphemeralDataProtectionProvider());
            var pwdProt = protector.Protect(pwdOk);

            await using (var conn = new NpgsqlConnection(_db.ConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("""
                    UPDATE public.configuracion_fiscal
                    SET razon_social = 'Supermercado Real S.R.L.',
                        cuit = '30712345679',
                        condicion_iva = 'RESPONSABLE_INSCRIPTO',
                        punto_venta = 7,
                        modo_afip = 'HOMOLOGACION',
                        certificado_pfx_path = @pfx,
                        certificado_password = @pwd,
                        wsaa_token = NULL, wsaa_sign = NULL, wsaa_expira_en = NULL
                    WHERE id = 1;
                    """, conn);
                cmd.Parameters.AddWithValue("pfx", pfxValido);
                cmd.Parameters.AddWithValue("pwd", pwdProt ?? string.Empty);
                await cmd.ExecuteNonQueryAsync();
            }

            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
                .Build();
            var afip = new AfipService(cfg, httpFactory: null!, protector, new FakeArcaDiagTransport { UltimoAutorizado = 42 });

            var diag = await afip.ProbarConfiguracionArcaAsync();
            Assert.True(diag.Ok);
            Assert.True(diag.Certificado.Valido);
            Assert.True(diag.WsaaOk);
            Assert.True(diag.WsfeOk);
            Assert.Equal(42L, diag.UltimoComprobanteAutorizado);
            Assert.Contains("PV 0007", diag.Mensaje);
        }
        finally
        {
            if (File.Exists(pfxValido)) File.Delete(pfxValido);
            if (File.Exists(pfxVencido)) File.Delete(pfxVencido);
        }
    }

    [Fact]
    public async Task ChecklistProduccion_EvaluaEstadoRealEnServidorYDetectaPendientesYListos()
    {
        var pwdOk = "ClavePfxProd!";
        var pfxValido = CrearPfxTemporal("CN=Supermercado Prod S.A.", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365), pwdOk);
        var backupExtDir = Path.Combine(Path.GetTempPath(), $"safiepos_bkp_ext_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupExtDir);

        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
            .Build();
        var protector = new SecretProtector(new EphemeralDataProtectionProvider());
        var ctrl = new MantenimientoController(new SistemaRepository(ds), new BackupService(cfg), protector);

        try
        {
            // 1. Con modo SIMULADO y sin carpeta externa -> ARCA_FISCAL PENDIENTE y BACKUP_EXTERNO ADVERTENCIA
            await using (var conn = new NpgsqlConnection(_db.ConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("""
                    UPDATE public.configuracion_fiscal SET modo_afip = 'SIMULADO', cuit = '20000000001' WHERE id = 1;
                    UPDATE public.configuracion_operativa SET backup_carpeta_externa = NULL WHERE id = 1;
                    """, conn);
                await cmd.ExecuteNonQueryAsync();
            }

            var res1 = await ctrl.ChecklistProduccion();
            var ok1 = Assert.IsType<OkObjectResult>(res1.Result);
            var dto1 = Assert.IsType<ChecklistProduccionResumenDto>(ok1.Value);

            Assert.Equal(7, dto1.Total);
            Assert.Equal("PENDIENTE", Assert.Single(dto1.Items, i => i.Codigo == "ARCA_FISCAL").Estado);
            Assert.Equal("ADVERTENCIA", Assert.Single(dto1.Items, i => i.Codigo == "BACKUP_EXTERNO").Estado);
            var dbItem = Assert.Single(dto1.Items, i => i.Codigo == "ESQUEMA_BD");
            Assert.Equal("OK", dbItem.Estado);
            Assert.Contains("031_operacion_piso_y_etiquetas_precio.sql", dbItem.Detalle);

            // 2. Configurando PRODUCCION + .pfx válido + carpeta externa existente -> ambos pasan a OK
            var pwdProt = protector.Protect(pwdOk);
            await using (var conn = new NpgsqlConnection(_db.ConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("""
                    UPDATE public.configuracion_fiscal
                    SET razon_social = 'Supermercado Prod S.A.',
                        cuit = '30712345679',
                        modo_afip = 'PRODUCCION',
                        punto_venta = 3,
                        certificado_pfx_path = @pfx,
                        certificado_password = @pwd
                    WHERE id = 1;
                    UPDATE public.configuracion_operativa SET backup_carpeta_externa = @ext WHERE id = 1;
                    """, conn);
                cmd.Parameters.AddWithValue("pfx", pfxValido);
                cmd.Parameters.AddWithValue("pwd", pwdProt ?? string.Empty);
                cmd.Parameters.AddWithValue("ext", backupExtDir);
                await cmd.ExecuteNonQueryAsync();
            }

            var res2 = await ctrl.ChecklistProduccion();
            var ok2 = Assert.IsType<OkObjectResult>(res2.Result);
            var dto2 = Assert.IsType<ChecklistProduccionResumenDto>(ok2.Value);

            Assert.Equal("OK", Assert.Single(dto2.Items, i => i.Codigo == "ARCA_FISCAL").Estado);
            Assert.Equal("OK", Assert.Single(dto2.Items, i => i.Codigo == "BACKUP_EXTERNO").Estado);
        }
        finally
        {
            if (File.Exists(pfxValido)) File.Delete(pfxValido);
            if (Directory.Exists(backupExtDir)) Directory.Delete(backupExtDir, true);
        }
    }
}
