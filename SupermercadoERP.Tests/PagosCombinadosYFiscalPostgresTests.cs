using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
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

public class PagosCombinadosYFiscalPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public PagosCombinadosYFiscalPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private sealed class CapturingAfipSoapTransport : IAfipSoapTransport
    {
        private long _ultimoAutorizado = 500;
        private readonly object _sync = new();
        public List<(short Tipo, string Xml)> SolicitudesCae { get; } = new();
        public bool RedCaida { get; set; }

        public Task<string> EnviarSoapAsync(string url, string soapAction, string soapXml, CancellationToken ct = default)
        {
            if (RedCaida)
                throw new HttpRequestException("Sin conexión con ARCA (simulada)");

            var doc = XDocument.Parse(soapXml);

            if (soapAction.EndsWith("FECompUltimoAutorizado", StringComparison.Ordinal))
            {
                long ult;
                lock (_sync) { ult = _ultimoAutorizado; }
                return Task.FromResult($"""
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECompUltimoAutorizadoResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECompUltimoAutorizadoResult><CbteNro>{ult}</CbteNro></FECompUltimoAutorizadoResult>
                        </FECompUltimoAutorizadoResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """);
            }

            if (soapAction.EndsWith("FECompConsultar", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECompConsultarResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECompConsultarResult/>
                        </FECompConsultarResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """);
            }

            if (soapAction.EndsWith("FECAESolicitar", StringComparison.Ordinal))
            {
                var tipo = short.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteTipo").Value, CultureInfo.InvariantCulture);
                var nro = long.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteDesde").Value, CultureInfo.InvariantCulture);
                lock (_sync)
                {
                    SolicitudesCae.Add((tipo, soapXml));
                    if (nro > _ultimoAutorizado) _ultimoAutorizado = nro;
                }

                var cae = $"76{(nro % 1000000000000):D12}";
                var vto = DateOnly.FromDateTime(DateTime.Today.AddDays(10)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                return Task.FromResult($"""
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECAESolicitarResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECAESolicitarResult>
                            <FeCabResp><Resultado>A</Resultado></FeCabResp>
                            <FeDetResp><FECAEDetResponse><CAE>{cae}</CAE><CAEFchVto>{vto}</CAEFchVto></FECAEDetResponse></FeDetResp>
                          </FECAESolicitarResult>
                        </FECAESolicitarResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """);
            }

            throw new NotSupportedException($"Acción SOAP no soportada: {soapAction}");
        }
    }

    private AfipService CrearAfipService(IAfipSoapTransport transport)
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString
            })
            .Build();
        var protector = new SecretProtector(new EphemeralDataProtectionProvider());
        return new AfipService(cfg, httpFactory: null!, protector, transport);
    }

    private FiscalContingenciaService CrearContingenciaService(AfipService afip)
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString
            })
            .Build();
        return new FiscalContingenciaService(cfg, afip);
    }

    private async Task ConfigurarFiscalHomologacionAsync(int puntoVenta)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.configuracion_fiscal
            SET razon_social = 'Supermercado Audit Test S.A.',
                cuit = '30712345679',
                condicion_iva = 'RESPONSABLE_INSCRIPTO',
                punto_venta = @pv,
                modo_afip = 'HOMOLOGACION',
                wsaa_token = 'TOKEN_TEST_VALIDO',
                wsaa_sign = 'SIGN_TEST_VALIDO',
                wsaa_expira_en = NOW() + INTERVAL '8 hours',
                actualizado_en = NOW()
            WHERE id = 1;
            """, conn);
        cmd.Parameters.AddWithValue("pv", puntoVenta);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> CrearUsuarioAsync(string username, string rol = "SUPERVISOR")
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        return (await auth.CrearUsuarioAsync(username, hash, rol, debeCambiarPassword: false))!.Value;
    }

    private async Task<long> CrearProductoConStockAsync(
        string prefijo, decimal precioVenta, decimal ivaPorcentaje = 21m, decimal? costo = null, decimal stockInicial = 100m)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();

        await using var cmdCat = new NpgsqlCommand(
            "INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
        cmdCat.Parameters.AddWithValue("n", $"Cat_{prefijo}");
        var catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());

        var costoFinal = costo ?? Math.Round(precioVenta * 0.5m, 2);
        await using var cmdProd = new NpgsqlCommand("""
            INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                   es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
            VALUES (@cat, @ci, @cb, @desc, 'UN', FALSE, @iva, @costo, @precio, 1, TRUE, @costo)
            RETURNING id;
            """, conn);
        cmdProd.Parameters.AddWithValue("cat", catId);
        cmdProd.Parameters.AddWithValue("ci", $"CI_{prefijo}");
        cmdProd.Parameters.AddWithValue("cb", $"779{Random.Shared.Next(100000000, 999999999)}");
        cmdProd.Parameters.AddWithValue("desc", $"Prod {prefijo}");
        cmdProd.Parameters.AddWithValue("iva", ivaPorcentaje);
        cmdProd.Parameters.AddWithValue("costo", costoFinal);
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
    public async Task Hallazgo1_NotaCredito_DebeCalcularPorAlicuotasRealesYNoHardcodearIva21()
    {
        var tag = $"h1_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prod21 = await CrearProductoConStockAsync($"{tag}_21", precioVenta: 1210m, ivaPorcentaje: 21m);
        var prod105 = await CrearProductoConStockAsync($"{tag}_105", precioVenta: 1105m, ivaPorcentaje: 10.5m);
        var prodEx = await CrearProductoConStockAsync($"{tag}_ex", precioVenta: 500m, ivaPorcentaje: 0m);

        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(7000, 7200), 1000m));

        try
        {
            await ConfigurarFiscalHomologacionAsync(puntoVenta: 21);
            var transport = new CapturingAfipSoapTransport();
            var afip = CrearAfipService(transport);

            // Venta mixta: 21% ($1210 -> 1000+210) + 10.5% ($1105 -> 1000+105) + Exento ($500) = $2815
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [
                    new RegistrarVentaItemDto(prod21, 1m, 1210m, 600m, 21m),
                    new RegistrarVentaItemDto(prod105, 1m, 1105m, 550m, 10.5m),
                    new RegistrarVentaItemDto(prodEx, 1m, 500m, 250m, 0m)
                ],
                [new RegistrarVentaPagoDto(1, 2815m, null)]));

            var fact = await afip.EmitirFacturaVentaAsync(venta.Id);
            Assert.Equal(2000m, fact.ImporteNeto);
            Assert.Equal(315m, fact.ImporteIva);
            Assert.Equal(500m, fact.ImporteExento);

            // Devolución parcial SOLO del ítem al 10.5% ($1105)
            var dev = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, 1, "Devolución ítem 10.5%",
                [new RegistrarDevolucionItemDto(prod105, 1m)]));

            var ncParcial = await afip.EmitirNotaCreditoVentaAsync(venta.Id, dev.Id, montoParcial: dev.TotalReintegrado);

            Assert.Equal(1000m, ncParcial.ImporteNeto);
            Assert.Equal(105m, ncParcial.ImporteIva);
            Assert.Equal(0m, ncParcial.ImporteExento);
            Assert.Equal(1105m, ncParcial.ImporteTotal);

            var xmlNc = transport.SolicitudesCae.Last(s => s.Tipo == 8).Xml;
            var docNc = XDocument.Parse(xmlNc);
            var alics = docNc.Descendants().Where(e => e.Name.LocalName == "AlicIva").ToList();
            var alic105 = Assert.Single(alics);
            Assert.Equal("4", alic105.Elements().First(e => e.Name.LocalName == "Id").Value);
            Assert.Equal("1000.00", alic105.Elements().First(e => e.Name.LocalName == "BaseImp").Value);
            Assert.Equal("105.00", alic105.Elements().First(e => e.Name.LocalName == "Importe").Value);

            // Venta 2: Anulación total de venta mixta -> NC total debe preservar ambas alícuotas (4 y 5) y Exento
            var venta2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [
                    new RegistrarVentaItemDto(prod21, 1m, 1210m, 600m, 21m),
                    new RegistrarVentaItemDto(prod105, 1m, 1105m, 550m, 10.5m),
                    new RegistrarVentaItemDto(prodEx, 1m, 500m, 250m, 0m)
                ],
                [new RegistrarVentaPagoDto(1, 2815m, null)]));

            await afip.EmitirFacturaVentaAsync(venta2.Id);
            await ventaRepo.AnularVentaAsync(venta2.Id, uid, "Anulación total mixta");
            var ncTotal = await afip.EmitirNotaCreditoVentaAsync(venta2.Id);

            Assert.Equal(2000m, ncTotal.ImporteNeto);
            Assert.Equal(315m, ncTotal.ImporteIva);
            Assert.Equal(500m, ncTotal.ImporteExento);

            var xmlNcTotal = transport.SolicitudesCae.Last(s => s.Tipo == 8).Xml;
            var docNcTotal = XDocument.Parse(xmlNcTotal);
            var idsAlic = docNcTotal.Descendants()
                .Where(e => e.Name.LocalName == "AlicIva")
                .Select(a => a.Elements().First(e => e.Name.LocalName == "Id").Value)
                .OrderBy(x => x)
                .ToList();
            Assert.Equal(new[] { "4", "5" }, idsAlic);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 1000m);
        }
    }

    [Fact]
    public async Task Hallazgo2_FacturarVentaAnuladaEnContingencia_DebeRechazarseYNoEmitirFactura()
    {
        var tag = $"h2_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(7201, 7400), 1000m));

        try
        {
            await ConfigurarFiscalHomologacionAsync(puntoVenta: 22);
            var transport = new CapturingAfipSoapTransport();
            var afip = CrearAfipService(transport);
            var contingencia = CrearContingenciaService(afip);

            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 1000m, null)]));

            await contingencia.EncolarAsync(venta.Id, "Corte de red inicial");
            Assert.True(await ventaRepo.AnularVentaAsync(venta.Id, uid, "Anulada antes de facturar"));

            // 1. Llamar directamente a EmitirFacturaVentaAsync debe rechazar la venta anulada sin tocar ARCA
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => afip.EmitirFacturaVentaAsync(venta.Id));
            Assert.Empty(transport.SolicitudesCae);

            // 2. Procesar contingencia tampoco debe emitir factura para una venta anulada
            var (emitidos, pendientes) = await contingencia.ProcesarPendientesAsync();
            Assert.Equal(0, emitidos);
            Assert.Equal(0, pendientes);
            Assert.Empty(transport.SolicitudesCae);

            var items = await contingencia.ListarAsync(50);
            var entry = Assert.Single(items, i => i.VentaId == venta.Id);
            Assert.NotEqual("PENDIENTE", entry.Estado);
            Assert.NotEqual("EMITIDO", entry.Estado);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 1000m);
        }
    }

    [Fact]
    public async Task Hallazgo3_FalloNcAutomaticaAlAnular_DebeEncolarseEnContingencia()
    {
        var tag = $"h3_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(7401, 7600), 1000m));

        try
        {
            await ConfigurarFiscalHomologacionAsync(puntoVenta: 23);
            var transport = new CapturingAfipSoapTransport();
            var afip = CrearAfipService(transport);
            var contingencia = CrearContingenciaService(afip);

            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 1000m, null)]));

            await afip.EmitirFacturaVentaAsync(venta.Id);

            // Se corta la red justo al anular -> la NC automática falla y debe encolarse en contingencia
            transport.RedCaida = true;
            var ctrl = new VentasController(ventaRepo, afip, new SupervisorTokenService(), auditoria: null, contingencia: contingencia);
            ctrl.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, uid.ToString()),
                        new Claim(ClaimTypes.Name, $"{tag}_sup"),
                        new Claim(ClaimTypes.Role, "SUPERVISOR")
                    ], "test"))
                }
            };

            var action = await ctrl.Anular(venta.Id, new AnularVentaRequestDto("Error con ARCA caído", cajaId));
            Assert.IsType<OkObjectResult>(action);

            var cola = await contingencia.ListarAsync(50);
            var itemNc = Assert.Single(cola, c => c.VentaId == venta.Id && c.TipoComprobante == "NOTA_CREDITO" && c.DevolucionId == null);
            Assert.Equal("PENDIENTE", itemNc.Estado);

            // Al volver la red, ProcesarPendientesAsync emite la NC y marca EMITIDO
            transport.RedCaida = false;
            var (emitidos, pendientes) = await contingencia.ProcesarPendientesAsync();
            Assert.True(emitidos >= 1);
            Assert.Equal(0, pendientes);

            var colaPost = await contingencia.ListarAsync(50);
            var itemPost = Assert.Single(colaPost, c => c.Id == itemNc.Id);
            Assert.Equal("EMITIDO", itemPost.Estado);

            // Venta 2: devolución parcial con ARCA caído -> NC parcial encolada + reintento vía endpoint FiscalController
            var venta2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 2m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 2000m, null)]));
            await afip.EmitirFacturaVentaAsync(venta2.Id);

            transport.RedCaida = true;
            var devRes = await ctrl.RegistrarDevolucion(venta2.Id, new RegistrarDevolucionDto(
                venta2.Id, cajaId, uid, 1, "Devolución con red caída",
                [new RegistrarDevolucionItemDto(prodId, 1m)]));
            var created = Assert.IsType<ObjectResult>(devRes);
            Assert.Equal(201, created.StatusCode);

            var devs = await ventaRepo.ObtenerDevolucionesPorVentaAsync(venta2.Id);
            var devId = Assert.Single(devs).Id;

            var colaDev = await contingencia.ListarAsync(50);
            Assert.Contains(colaDev, c => c.VentaId == venta2.Id && c.TipoComprobante == "NOTA_CREDITO" && c.DevolucionId == devId && c.Estado == "PENDIENTE");

            // Reintentar NC parcial puntual desde FiscalController.EmitirNotaCreditoDevolucion
            transport.RedCaida = false;
            var fiscalCtrl = new FiscalController(
                repository: null!,
                afip: afip,
                contingencia: contingencia,
                secrets: new SecretProtector(new EphemeralDataProtectionProvider()));
            var retryNc = await fiscalCtrl.EmitirNotaCreditoDevolucion(venta2.Id, devId, CancellationToken.None);
            var okNc = Assert.IsType<OkObjectResult>(retryNc.Result);
            var ncEmitida = Assert.IsType<ResultadoComprobanteFiscal>(okNc.Value);
            Assert.Equal(1000m, ncEmitida.ImporteTotal);

            var colaDevPost = await contingencia.ListarAsync(50);
            Assert.Contains(colaDevPost, c => c.DevolucionId == devId && c.Estado == "EMITIDO");
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 1000m);
        }
    }

    [Fact]
    public async Task Hallazgo4_DevolucionesParcialesQueSuman100PorCiento_DebenMarcarEstadoFiscalAnuladaNc()
    {
        var tag = $"h4_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(7601, 7800), 1000m));

        try
        {
            await ConfigurarFiscalHomologacionAsync(puntoVenta: 24);
            var transport = new CapturingAfipSoapTransport();
            var afip = CrearAfipService(transport);

            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 2m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 2000m, null)]));

            await afip.EmitirFacturaVentaAsync(venta.Id);

            var dev1 = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, 1, "Parcial 1", [new RegistrarDevolucionItemDto(prodId, 1m)]));
            await afip.EmitirNotaCreditoVentaAsync(venta.Id, dev1.Id, montoParcial: dev1.TotalReintegrado);

            var det1 = await ventaRepo.ObtenerPorIdAsync(venta.Id);
            Assert.Equal("FACTURADA", det1!.EstadoFiscal);

            var dev2 = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, 1, "Parcial 2 (completa 100%)", [new RegistrarDevolucionItemDto(prodId, 1m)]));
            await afip.EmitirNotaCreditoVentaAsync(venta.Id, dev2.Id, montoParcial: dev2.TotalReintegrado);

            var det2 = await ventaRepo.ObtenerPorIdAsync(venta.Id);
            Assert.Equal("ANULADA_NC", det2!.EstadoFiscal);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 1000m);
        }
    }

    [Fact]
    public async Task Hallazgo5_Reportes_ResumenDiarioRentabilidadYLibroIva_DebenDescontarDevolucionesYDescuentoGeneral()
    {
        var tag = $"h5_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prodId = await CrearProductoConStockAsync(tag, precioVenta: 1210m, ivaPorcentaje: 21m, costo: 600m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var repRepo = new ReporteRepository(_db.ConnectionString);
        var hoy = DateOnly.FromDateTime(DateTime.Now);

        var resumenAntes = await repRepo.ObtenerResumenDiarioAsync(hoy);
        var efecAntes = resumenAntes.PorMedioPago
            .FirstOrDefault(m => m.MedioPago.Equals("EFECTIVO", StringComparison.OrdinalIgnoreCase))?.Total ?? 0m;

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(7801, 8000), 1000m));
        try
        {
            // 2 unidades x $1210 = $2420 subtotal, descuento general $242 -> total $2178 (neto $1800, IVA $378)
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), Descuento: 242m,
                [new RegistrarVentaItemDto(prodId, 2m, 1210m, 600m, 21m)],
                [new RegistrarVentaPagoDto(1, 2178m, null)]));
            Assert.Equal(2178m, venta.Total);

            // Devolución parcial de 1 unidad -> reintegro $1089 (neto $900, IVA $189)
            var dev = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, 1, "Devolución 1 unidad",
                [new RegistrarDevolucionItemDto(prodId, 1m)]));
            Assert.Equal(1089m, dev.TotalReintegrado);

            // 1. Resumen Diario debe descontar la devolución ($2178 - $1089 = $1089)
            var resumenDespues = await repRepo.ObtenerResumenDiarioAsync(hoy);
            var efecDespues = resumenDespues.PorMedioPago
                .FirstOrDefault(m => m.MedioPago.Equals("EFECTIVO", StringComparison.OrdinalIgnoreCase))?.Total ?? 0m;
            Assert.Equal(1089m, resumenDespues.TotalVendido - resumenAntes.TotalVendido);
            Assert.Equal(1089m, efecDespues - efecAntes);

            // 2. Rentabilidad debe reflejar 1 unidad neta, venta $1089, costo $600, ganancia $489
            var rent = await repRepo.ObtenerRentabilidadAsync(hoy, hoy);
            var prodRent = Assert.Single(rent.PorProducto, p => p.ProductoId == prodId);
            Assert.Equal(1m, prodRent.CantidadVendida);
            Assert.Equal(1089m, prodRent.VentaTotal);
            Assert.Equal(600m, prodRent.CostoTotal);
            Assert.Equal(489m, prodRent.Ganancia);

            // 3. Libro IVA Ventas debe descontar v.descuento en la venta Y reflejar la devolución parcial
            var libro = await repRepo.ObtenerLibroIvaVentasAsync(hoy, hoy);
            var filasVenta = libro.Where(l => l.VentaId == venta.Id).ToList();
            Assert.NotEmpty(filasVenta);
            Assert.Equal(900m, filasVenta.Sum(f => f.NetoGravado));
            Assert.Equal(189m, filasVenta.Sum(f => f.IvaTotal));
            Assert.Equal(1089m, filasVenta.Sum(f => f.Total));
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 2089m);
        }
    }

    [Fact]
    public async Task Hallazgo6_DevolucionSobrePagoCombinado_NoPuedeDevolverMasEfectivoQueElCobradoEnEfectivo()
    {
        var tag = $"h6_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(8001, 8200), 10000m));

        try
        {
            // Venta de $10.000 = $2.000 Efectivo + $8.000 Débito
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 10m, 1000m, 500m, 21m)],
                [
                    new RegistrarVentaPagoDto(1, 2000m, null),
                    new RegistrarVentaPagoDto(2, 8000m, "LOTE-123-CUPON-45")
                ]));

            // Intentar devolver $6.000 en Efectivo cuando solo se cobraron $2.000 en Efectivo -> DEBE fallar
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                    venta.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Intento exceso efectivo",
                    Items: [new RegistrarDevolucionItemDto(prodId, 6m)])));

            // Devolver $2.000 en Efectivo -> permitido
            var devEfec = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Devolución hasta tope efectivo",
                Items: [new RegistrarDevolucionItemDto(prodId, 2m)]));
            Assert.Equal(2000m, devEfec.TotalReintegrado);

            // Intentar devolver $1.000 más en Efectivo (ya se agotaron los $2.000 cobrados en efectivo) -> DEBE fallar
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                    venta.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Segundo intento exceso efectivo",
                    Items: [new RegistrarDevolucionItemDto(prodId, 1m)])));

            // Devolver $3.000 por Débito SIN referencia de reversa -> DEBE fallar
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                    venta.Id, cajaId, uid, MedioPagoId: 2, Motivo: "Sin referencia reversa",
                    Items: [new RegistrarDevolucionItemDto(prodId, 3m)])));

            // Devolver $3.000 por Débito CON referencia de reversa -> OK y persiste referencia_reversa
            var devDebito = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                venta.Id, cajaId, uid, MedioPagoId: 2, Motivo: "Reversa parcial en posnet",
                Items: [new RegistrarDevolucionItemDto(prodId, 3m)],
                ReferenciaReversa: "REV-POSNET-8899"));
            Assert.Equal(3000m, devDebito.TotalReintegrado);

            var hist = await ventaRepo.ObtenerDevolucionesPorVentaAsync(venta.Id);
            var regDeb = Assert.Single(hist, d => d.Id == devDebito.Id);
            Assert.Equal("REV-POSNET-8899", regDeb.ReferenciaReversa);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 10000m);
        }
    }

    [Fact]
    public async Task Hallazgo7_AnulacionEfectivoDeCajaAbiertaOtroCajero_ExigeConfirmacionExplicita()
    {
        var tag = $"h7_{Guid.NewGuid():N}"[..10];
        var cajeroId = await CrearUsuarioAsync($"{tag}_cajero", "CAJERO");
        var supId = await CrearUsuarioAsync($"{tag}_sup", "SUPERVISOR");
        var prodId = await CrearProductoConStockAsync(tag, 1000m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);

        var cajaCajeroId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, cajeroId, (short)Random.Shared.Next(8201, 8400), 5000m));
        try
        {
            var venta = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaCajeroId, cajeroId, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 5m, 1000m, 500m, 21m)],
                [
                    new RegistrarVentaPagoDto(1, 2000m, null),
                    new RegistrarVentaPagoDto(2, 3000m, "POSNET-7788")
                ]));

            // Supervisor intenta anular sin confirmación explícita mientras la caja del cajero sigue abierta -> DEBE rechazar
            var exAjena = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ventaRepo.AnularVentaAsync(venta.Id, supId, "Error del cajero"));
            Assert.Contains("CONFIRMACION_CAJA_AJENA", exAjena.Message);

            // Con confirmación explícita -> permite anular y registra contracargo pendiente para el pago electrónico ($3.000 Débito)
            var ok = await ventaRepo.AnularVentaAsync(venta.Id, supId, "Error del cajero confirmado", confirmarImpactoCajaAjena: true);
            Assert.True(ok);

            var contracargos = await ventaRepo.ObtenerContracargosAsync("PENDIENTE", venta.Id);
            var cc = Assert.Single(contracargos);
            Assert.Equal(3000m, cc.Monto);
            Assert.Equal("POSNET-7788", cc.ReferenciaOriginal);
            Assert.Equal("PENDIENTE", cc.Estado);

            // Resolver el contracargo con referencia de reversa
            Assert.True(await ventaRepo.ResolverContracargoAsync(cc.Id, supId, "REV-CUPON-7788", "Anulado en lote posnet"));
            var resueltos = await ventaRepo.ObtenerContracargosAsync("RESUELTO", venta.Id);
            var ccRes = Assert.Single(resueltos);
            Assert.Equal("REV-CUPON-7788", ccRes.ReferenciaReversa);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaCajeroId, 7000m);
        }
    }
}
