using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class PagosYTicketsSimuladosUnitTests
{
    [Fact]
    public void PosCalculationService_ValidarPagos_RechazaNoEfectivoMayorAlTotalYCalculaVueltoExacto()
    {
        // Débito > total -> rechazado
        var r1 = PosCalculationService.ValidarPagos(1000m, [(false, 1200m)]);
        Assert.False(r1.Valido);

        // Débito + QR > total -> rechazado
        var r2 = PosCalculationService.ValidarPagos(1000m, [(false, 600m), (false, 500m)]);
        Assert.False(r2.Valido);

        // No-efectivo cubre todo + efectivo extra -> rechazado
        var r3 = PosCalculationService.ValidarPagos(1000m, [(false, 1000m), (true, 200m)]);
        Assert.False(r3.Valido);

        // Combinado válido: Débito $400 + Efectivo $1000 para total $1000 -> vuelto $400
        var r4 = PosCalculationService.ValidarPagos(1000m, [(false, 400m), (true, 1000m)]);
        Assert.True(r4.Valido);
        Assert.Equal(400m, r4.Vuelto);
    }

    [Fact]
    public void TicketService_ModoSimulado_EsImposibleDeConfundirConComprobanteReal()
    {
        var venta = new SupermercadoERP.Desktop.Services.VentaDetalleDto(
            Id: 99, SucursalId: 1, CajaId: 1, UsuarioId: 1,
            Subtotal: 1500m, Descuento: 0m, Total: 1500m,
            Estado: "COMPLETADA", EstadoFiscal: "FACTURADA",
            CreadoEn: DateTimeOffset.UtcNow,
            Items: [new SupermercadoERP.Desktop.Services.VentaItemDetalleDto(1, "Yerba 1kg", 1m, 1500m, 1500m, 0m, 0m)],
            Pagos: [new SupermercadoERP.Desktop.Services.VentaPagoDetalleDto(1, "EFECTIVO", 1500m, null)]
        );

        var fiscal = new SupermercadoERP.Desktop.Services.ConfiguracionFiscalDto(
            "Supermercado Demo S.A.", "30712345679", "RESPONSABLE_INSCRIPTO", 1,
            null, null, "Av. Siempre Viva 123", "SIMULADO", null, false);

        var compSimulado = new ComprobanteFiscalDto(
            Id: 1, VentaId: 99, TipoComprobanteAfip: 6, Letra: "B", PuntoVenta: 1, NumeroComprobante: 5,
            Cae: "SIMULADO-20261230180000", CaeVencimiento: "2027-01-09", FechaEmision: "2026-12-30",
            ImporteTotal: 1500m, Modo: "SIMULADO", Resultado: "APROBADO", QrUrl: "");

        var termicoSim = TicketService.ConstruirTextoTermico(venta, 42, "Supermercado Demo", fiscal, compSimulado);
        Assert.Contains("DOCUMENTO NO VALIDO COMO FACTURA", termicoSim);
        Assert.Contains("MODO SIMULADO", termicoSim);
        Assert.DoesNotContain("Comprobante Autorizado ARCA", termicoSim);
        Assert.DoesNotContain("FACTURA B", termicoSim);

        var htmlSim = TicketService.ConstruirHtmlFacturaA4(venta, fiscal, compSimulado, "Supermercado Demo");
        Assert.Contains("DOCUMENTO NO VÁLIDO COMO FACTURA", htmlSim);
        Assert.Contains("MODO SIMULADO", htmlSim);
        Assert.DoesNotContain("Comprobante Autorizado ARCA", htmlSim);
        Assert.DoesNotContain("afip.gob.ar/fe/qr/", htmlSim);
        Assert.Contains(">X<", htmlSim);

        // Un comprobante real en PRODUCCION conserva el formato legal ARCA
        var compReal = compSimulado with
        {
            Modo = "PRODUCCION",
            Cae = "74123456789012",
            QrUrl = "https://www.afip.gob.ar/fe/qr/?p=eyJ2ZXIiOjF9"
        };
        var termicoReal = TicketService.ConstruirTextoTermico(venta, 42, "Supermercado Demo", fiscal with { ModoAfip = "PRODUCCION" }, compReal);
        Assert.Contains("FACTURA B", termicoReal);
        Assert.Contains("Comprobante Autorizado ARCA", termicoReal);
        Assert.Contains("74123456789012", termicoReal);
        Assert.DoesNotContain("MODO SIMULADO", termicoReal);
    }
}

public class ConsistenciaFase3PostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public ConsistenciaFase3PostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private async Task<long> CrearUsuarioAsync(string username, string rol = "CAJERO")
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        return (await auth.CrearUsuarioAsync(username, hash, rol, debeCambiarPassword: false))!.Value;
    }

    private async Task<long> CrearProductoConStockAsync(string prefijo, decimal precioVenta, decimal stockInicial)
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

    private async Task<decimal> LeerStockAsync(long productoId)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT cantidad FROM stock WHERE sucursal_id = 1 AND producto_id = @p;", conn);
        cmd.Parameters.AddWithValue("p", productoId);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync());
    }

    private async Task ConfigurarPermitirVentaSinStockAsync(bool permitir)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.configuracion_operativa SET permitir_venta_sin_stock = @v WHERE id = 1;", conn);
        cmd.Parameters.AddWithValue("v", permitir);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task VentasSimultaneas_MismoProducto_MantieneStockExactoSinDeadlockNiNegativo()
    {
        var tag = $"conc_{Guid.NewGuid():N}"[..12];
        var prodId = await CrearProductoConStockAsync(tag, precioVenta: 500m, stockInicial: 10m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);

        // Abrir 10 cajas distintas para simular 10 cajeros compitiendo por el mismo producto
        var cajas = new List<(long UsuarioId, long CajaId)>();
        short baseCaja = (short)Random.Shared.Next(3000, 3500);
        for (int i = 0; i < 10; i++)
        {
            var uid = await CrearUsuarioAsync($"{tag}_u{i}");
            var cid = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)(baseCaja + i), 1000m));
            cajas.Add((uid, cid));
        }

        await ConfigurarPermitirVentaSinStockAsync(false);
        try
        {
            // Lanzar 15 compras concurrentes de 1 unidad sobre stock inicial de 10
            var tareas = Enumerable.Range(0, 15).Select(async idx =>
            {
                var (uid, cid) = cajas[idx % cajas.Count];
                try
                {
                    await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                        SucursalId: 1,
                        CajaId: cid,
                        UsuarioId: uid,
                        IdempotencyKey: Guid.NewGuid(),
                        Descuento: 0m,
                        Items: [new RegistrarVentaItemDto(prodId, 1m, 500m, 300m, 21m, 0m)],
                        Pagos: [new RegistrarVentaPagoDto(1, 500m, null)]
                    ));
                    return true;
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("Stock insuficiente"))
                {
                    return false;
                }
            });

            var resultados = await Task.WhenAll(tareas);
            Assert.Equal(10, resultados.Count(ok => ok));
            Assert.Equal(5, resultados.Count(ok => !ok));
            Assert.Equal(0m, await LeerStockAsync(prodId));
        }
        finally
        {
            await ConfigurarPermitirVentaSinStockAsync(true);
            foreach (var (_, cid) in cajas)
                await cajaRepo.CerrarAsync(cid, 1500m);
        }
    }

    [Fact]
    public async Task PagosNoEfectivo_NoPuedenSuperarTotal_YArqueoNoSumaVueltoDeMas()
    {
        var tag = $"pag_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_cajero");
        var prodId = await CrearProductoConStockAsync(tag, precioVenta: 1500m, stockInicial: 50m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var clienteId = await clienteRepo.CrearAsync(new CrearClienteDto(
            $"Cli {tag}", "20111222334", null, null, null, 50000m));

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(3600, 3900), 2000m));

        // 1. Débito > total -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
                [new RegistrarVentaPagoDto(2, 1800m, null)])));

        // 2. Débito + QR > total -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
                [new RegistrarVentaPagoDto(2, 900m, null), new RegistrarVentaPagoDto(4, 700m, null)])));

        // 3. No-efectivo cubre todo + efectivo extra -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
                [new RegistrarVentaPagoDto(2, 1500m, null), new RegistrarVentaPagoDto(1, 500m, null)])));

        // 4. Cuenta Corriente + Débito > total -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
                [new RegistrarVentaPagoDto(6, 1000m, null), new RegistrarVentaPagoDto(2, 600m, null)],
                ClienteId: clienteId)));

        // 5. Pago combinado válido con vuelto: total $1500 = Débito $500 + Efectivo recibido $2000 (vuelto $1000)
        var resCombo = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, uid, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
            [new RegistrarVentaPagoDto(2, 500m, null), new RegistrarVentaPagoDto(1, 2000m, null)]));

        Assert.Equal(1500m, resCombo.Total);
        Assert.Equal(1000m, resCombo.Vuelto);

        // 6. Pago solo efectivo con vuelto: total $1500, recibido $5000 (vuelto $3500)
        var resEfec = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, uid, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 1m, 1500m, 900m, 21m)],
            [new RegistrarVentaPagoDto(1, 5000m, null)]));

        Assert.Equal(1500m, resEfec.Total);
        Assert.Equal(3500m, resEfec.Vuelto);

        // Verificar arqueo: montoInicial (2000) + efectivoNetoCombo (1000) + efectivoNetoSolo (1500) = 4500 (NO 9000!)
        var arqueo = await cajaRepo.ObtenerArqueoAsync(cajaId);
        Assert.NotNull(arqueo);
        Assert.Equal(2500m, arqueo!.VentasEfectivo);
        Assert.Equal(4500m, arqueo.MontoEsperadoEfectivo);
        Assert.Equal(3000m, arqueo.TotalVentasNeto); // 2500 efectivo + 500 débito

        // Cerrar contando exactamente $4500 -> diferencia 0
        var cierre = await cajaRepo.CerrarAsync(cajaId, 4500m);
        Assert.NotNull(cierre);
        Assert.Equal(4500m, cierre!.MontoEsperado);
        Assert.Equal(0m, cierre.Diferencia);
    }

    [Fact]
    public async Task Anulacion_Devoluciones_Y_CuentaCorriente_ConsistenciaCompletaEnArqueoYStock()
    {
        var tag = $"cons_{Guid.NewGuid():N}"[..12];
        var uid = await CrearUsuarioAsync($"{tag}_sup", "SUPERVISOR");
        var prodId = await CrearProductoConStockAsync(tag, precioVenta: 1000m, stockInicial: 20m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var clienteId = await clienteRepo.CrearAsync(new CrearClienteDto(
            $"Cliente {tag}", "20333444556", null, null, null, 5000m));

        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(4000, 4400), 1000m));

        // Venta 1: 4 unidades ($4000) = $1000 Efectivo + $3000 Cuenta Corriente
        var v1 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, uid, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 4m, 1000m, 600m, 21m)],
            [new RegistrarVentaPagoDto(1, 1000m, null), new RegistrarVentaPagoDto(6, 3000m, null)],
            ClienteId: clienteId));

        Assert.Equal(16m, await LeerStockAsync(prodId));
        Assert.Equal(3000m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);

        // Exceder límite de crédito ($3000 + $3000 > $5000) -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 3m, 1000m, 600m, 21m)],
                [new RegistrarVentaPagoDto(6, 3000m, null)],
                ClienteId: clienteId)));

        // Anular Venta 1 -> repone stock a 20 y revierte deuda cliente a $0
        Assert.True(await ventaRepo.AnularVentaAsync(v1.Id, uid, "Error de cobro"));
        Assert.Equal(20m, await LeerStockAsync(prodId));
        Assert.Equal(0m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);

        // Venta 2: 4 unidades ($4000) = $2000 Efectivo + $2000 Cuenta Corriente
        var v2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, uid, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 4m, 1000m, 600m, 21m)],
            [new RegistrarVentaPagoDto(1, 2000m, null), new RegistrarVentaPagoDto(6, 2000m, null)],
            ClienteId: clienteId));

        // Pago de Cuenta Corriente en efectivo ($1200) -> deuda queda $800, caja suma $1200
        await clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
            clienteId, uid, 1200m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Abono parcial"));
        Assert.Equal(800m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);

        // Pago mayor a la deuda ($900 > $800) -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            clienteRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
                clienteId, uid, 900m, MedioPagoId: 1, CajaId: cajaId, Descripcion: "Exceso")));

        // Devolución parcial de 1 unidad ($1000) pidiendo efectivo:
        // Como la venta aún tiene $800 de deuda impaga en Cta. Cte., primero cancela los $800 de deuda
        // y solo reintegra $200 en efectivo de la caja.
        var dev1 = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
            v2.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Producto dañado",
            Items: [new RegistrarDevolucionItemDto(prodId, 1m)]));
        Assert.Equal(1000m, dev1.TotalReintegrado);
        Assert.Equal(800m, dev1.MontoDescontadoCuentaCorriente);
        Assert.Equal(200m, dev1.MontoReintegradoMedio);
        Assert.Equal(0m, (await clienteRepo.ObtenerPorIdAsync(clienteId))!.SaldoActual);
        Assert.Equal(17m, await LeerStockAsync(prodId));

        // Intentar devolver 4 unidades cuando quedan 3 -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
                v2.Id, cajaId, uid, MedioPagoId: 1, Motivo: "Exceso devolución",
                Items: [new RegistrarDevolucionItemDto(prodId, 4m)])));

        // Intentar anular una venta que ya tiene devoluciones parciales -> rechazado
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ventaRepo.AnularVentaAsync(v2.Id, uid, "Intento anular con devoluciones"));

        // Arqueo esperado en efectivo:
        //   Inicial (1000) + Venta2 efectivo (2000) - Devolucion1 efectivo neto (200) + Cobro CC efectivo (1200) = 4000
        //   (Venta1 anulada NO debe sumar nada; los $800 de dev1 redujeron Cta. Cte., no caja)
        var arqueo = await cajaRepo.ObtenerArqueoAsync(cajaId);
        Assert.NotNull(arqueo);
        Assert.Equal(2000m, arqueo!.VentasEfectivo);
        Assert.Equal(200m, arqueo.DevolucionesEfectivo);
        Assert.Equal(1200m, arqueo.CobrosCuentaCorrienteEfectivo);
        Assert.Equal(4000m, arqueo.MontoEsperadoEfectivo);

        var cierre = await cajaRepo.CerrarAsync(cajaId, 4000m);
        Assert.Equal(0m, cierre!.Diferencia);
    }

    private sealed class FakeAfipSoapTransport : IAfipSoapTransport
    {
        private long _ultimoAutorizado = 100;
        private readonly ConcurrentDictionary<(int PtoVta, short Tipo, long Nro), (string Cae, string Vto)> _autorizados = new();
        private readonly object _sync = new();

        public int LlamadasSolicitarCae;
        public int LlamadasConsultar;
        public Func<long, Task>? AlSolicitarCaeAntesDeAutorizar;
        public Func<long, Task>? AlSolicitarCaeDespuesDeAutorizar;
        public Func<long, Task>? AlConsultar;
        public string? RechazoForzado;

        public async Task<string> EnviarSoapAsync(string url, string soapAction, string soapXml, CancellationToken ct = default)
        {
            var doc = XDocument.Parse(soapXml);

            if (soapAction.EndsWith("FECompUltimoAutorizado", StringComparison.Ordinal))
            {
                long ult;
                lock (_sync) { ult = _ultimoAutorizado; }
                return $"""
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECompUltimoAutorizadoResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECompUltimoAutorizadoResult><CbteNro>{ult}</CbteNro></FECompUltimoAutorizadoResult>
                        </FECompUltimoAutorizadoResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """;
            }

            if (soapAction.EndsWith("FECompConsultar", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref LlamadasConsultar);
                var ptoVta = int.Parse(doc.Descendants().First(e => e.Name.LocalName == "PtoVta").Value, CultureInfo.InvariantCulture);
                var tipo = short.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteTipo").Value, CultureInfo.InvariantCulture);
                var nro = long.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteNro").Value, CultureInfo.InvariantCulture);

                if (AlConsultar is not null)
                    await AlConsultar(nro);

                if (_autorizados.TryGetValue((ptoVta, tipo, nro), out var found))
                {
                    return $"""
                        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                          <soap:Body>
                            <FECompConsultarResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                              <FECompConsultarResult>
                                <ResultGet>
                                  <CodAutorizacion>{found.Cae}</CodAutorizacion>
                                  <FchVto>{found.Vto}</FchVto>
                                </ResultGet>
                              </FECompConsultarResult>
                            </FECompConsultarResponse>
                          </soap:Body>
                        </soap:Envelope>
                        """;
                }

                return """
                    <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                      <soap:Body>
                        <FECompConsultarResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                          <FECompConsultarResult/>
                        </FECompConsultarResponse>
                      </soap:Body>
                    </soap:Envelope>
                    """;
            }

            if (soapAction.EndsWith("FECAESolicitar", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref LlamadasSolicitarCae);
                var ptoVta = int.Parse(doc.Descendants().First(e => e.Name.LocalName == "PtoVta").Value, CultureInfo.InvariantCulture);
                var tipo = short.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteTipo").Value, CultureInfo.InvariantCulture);
                var nro = long.Parse(doc.Descendants().First(e => e.Name.LocalName == "CbteDesde").Value, CultureInfo.InvariantCulture);

                if (AlSolicitarCaeAntesDeAutorizar is not null)
                    await AlSolicitarCaeAntesDeAutorizar(nro);

                if (!string.IsNullOrWhiteSpace(RechazoForzado))
                {
                    return $"""
                        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
                          <soap:Body>
                            <FECAESolicitarResponse xmlns="http://ar.gov.afip.dif.FEV1/">
                              <FECAESolicitarResult>
                                <FeCabResp><Resultado>R</Resultado></FeCabResp>
                                <Errors><Err><Msg>{RechazoForzado}</Msg></Err></Errors>
                              </FECAESolicitarResult>
                            </FECAESolicitarResponse>
                          </soap:Body>
                        </soap:Envelope>
                        """;
                }

                var cae = $"75{(nro % 1000000000000):D12}";
                var vto = DateOnly.FromDateTime(DateTime.Today.AddDays(10)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                lock (_sync)
                {
                    _autorizados[(ptoVta, tipo, nro)] = (cae, vto);
                    if (nro > _ultimoAutorizado) _ultimoAutorizado = nro;
                }

                if (AlSolicitarCaeDespuesDeAutorizar is not null)
                    await AlSolicitarCaeDespuesDeAutorizar(nro);

                return $"""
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
                    """;
            }

            throw new NotSupportedException($"Acción SOAP no soportada en test: {soapAction}");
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

    private async Task ConfigurarFiscalAsync(string modoAfip, int puntoVenta)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.configuracion_fiscal
            SET razon_social = 'Supermercado Test S.A.',
                cuit = '30712345679',
                condicion_iva = 'RESPONSABLE_INSCRIPTO',
                punto_venta = @pv,
                modo_afip = @modo,
                wsaa_token = 'TOKEN_TEST_VALIDO',
                wsaa_sign = 'SIGN_TEST_VALIDO',
                wsaa_expira_en = NOW() + INTERVAL '8 hours',
                actualizado_en = NOW()
            WHERE id = 1;
            """, conn);
        cmd.Parameters.AddWithValue("pv", puntoVenta);
        cmd.Parameters.AddWithValue("modo", modoAfip);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<(long VentaId, long CajaId, long UsuarioId, long ProductoId)> CrearVentaSimpleAsync(string tag, decimal cantidad = 2m)
    {
        var uid = await CrearUsuarioAsync($"{tag}_u", "SUPERVISOR");
        var prodId = await CrearProductoConStockAsync(tag, 1000m, 50m);
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(5000, 6900), 1000m));

        var res = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, uid, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, cantidad, 1000m, 600m, 21m)],
            [new RegistrarVentaPagoDto(1, cantidad * 1000m, null)]));

        return (res.Id, cajaId, uid, prodId);
    }

    [Fact]
    public async Task Arca_DemoraYCorteConCaeAprobadoEnServidor_ReintentoRecuperaSinDuplicar()
    {
        var tag = $"afip1_{Guid.NewGuid():N}"[..12];
        var (ventaId, cajaId, _, _) = await CrearVentaSimpleAsync(tag);
        await ConfigurarFiscalAsync("HOMOLOGACION", puntoVenta: 11);

        var transport = new FakeAfipSoapTransport();
        var redCaida = true;
        transport.AlSolicitarCaeDespuesDeAutorizar = _ =>
            redCaida ? throw new TimeoutException("Corte de red justo después de que ARCA autorizó") : Task.CompletedTask;
        transport.AlConsultar = _ =>
            redCaida ? throw new HttpRequestException("Sin red para consultar todavía") : Task.CompletedTask;

        var afip = CrearAfipService(transport);

        // 1er intento: falla por corte de red tras autorizarse en ARCA -> queda PENDIENTE en DB
        await Assert.ThrowsAsync<InvalidOperationException>(() => afip.EmitirFacturaVentaAsync(ventaId));
        Assert.Equal(1, transport.LlamadasSolicitarCae);

        // Vuelve la red -> el reintento recupera vía FECompConsultar sin llamar otra vez a FECAESolicitar
        redCaida = false;
        var recuperada = await afip.EmitirFacturaVentaAsync(ventaId);
        Assert.Equal("APROBADO", recuperada.Resultado);
        Assert.StartsWith("75", recuperada.Cae);
        Assert.Equal(1, transport.LlamadasSolicitarCae); // 0 envíos duplicados!
        Assert.Contains("FECompConsultar", recuperada.Observaciones ?? "");

        // 3er intento (idempotencia) -> devuelve el mismo comprobante sin volver a contactar ARCA
        var idempotente = await afip.EmitirFacturaVentaAsync(ventaId);
        Assert.Equal(recuperada.ComprobanteId, idempotente.ComprobanteId);
        Assert.Equal(recuperada.NumeroComprobante, idempotente.NumeroComprobante);
        Assert.Equal(1, transport.LlamadasSolicitarCae);

        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.comprobantes_fiscales WHERE venta_id = @v;", conn);
        cmd.Parameters.AddWithValue("v", ventaId);
        Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

        await new CajaRepository(_db.ConnectionString).CerrarAsync(cajaId, 3000m);
    }

    [Fact]
    public async Task Arca_CorteAntesDeAutorizar_Y_Concurrencia_Y_NotasDeCredito_SinDuplicadosNiColision()
    {
        var tag = $"afip2_{Guid.NewGuid():N}"[..12];
        var (ventaId1, cajaId1, uid1, prodId1) = await CrearVentaSimpleAsync($"{tag}a", cantidad: 3m);
        var (ventaId2, cajaId2, uid2, _) = await CrearVentaSimpleAsync($"{tag}b", cantidad: 1m);
        await ConfigurarFiscalAsync("HOMOLOGACION", puntoVenta: 12);

        var transport = new FakeAfipSoapTransport();
        var bloquearPrimerEnvio = true;
        transport.AlSolicitarCaeAntesDeAutorizar = async _ =>
        {
            if (bloquearPrimerEnvio)
                throw new HttpRequestException("Corte antes de llegar a ARCA");
            await Task.Delay(50); // Demora simulada para probar concurrencia
        };
        transport.AlConsultar = _ =>
            bloquearPrimerEnvio ? throw new HttpRequestException("Sin red") : Task.CompletedTask;

        var afip = CrearAfipService(transport);

        // 1. Corte antes de autorizar -> queda PENDIENTE; al volver la red, FECompConsultar ve que no existía y emite limpio
        await Assert.ThrowsAsync<InvalidOperationException>(() => afip.EmitirFacturaVentaAsync(ventaId1));
        bloquearPrimerEnvio = false;

        // 2. Lanzar 4 reintentos concurrentes sobre ventaId1 -> advisory lock garantiza EXACTAMENTE 1 factura aprobada
        var resParalelos = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => afip.EmitirFacturaVentaAsync(ventaId1)));
        Assert.Single(resParalelos.Select(r => r.ComprobanteId).Distinct());
        Assert.Single(resParalelos.Select(r => r.NumeroComprobante).Distinct());

        // 3. Dos devoluciones parciales sobre ventaId1 -> 2 Notas de Crédito distintas sin colisión ni sobrescritura
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var d1 = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
            ventaId1, cajaId1, uid1, 1, "Dev parcial 1", [new RegistrarDevolucionItemDto(prodId1, 1m)]));
        var d2 = await ventaRepo.RegistrarDevolucionAsync(new RegistrarDevolucionDto(
            ventaId1, cajaId1, uid1, 1, "Dev parcial 2", [new RegistrarDevolucionItemDto(prodId1, 1m)]));

        var nc1 = await afip.EmitirNotaCreditoVentaAsync(ventaId1, d1.Id, montoParcial: d1.TotalReintegrado);
        var nc2 = await afip.EmitirNotaCreditoVentaAsync(ventaId1, d2.Id, montoParcial: d2.TotalReintegrado);
        Assert.NotEqual(nc1.ComprobanteId, nc2.ComprobanteId);
        Assert.NotEqual(nc1.NumeroComprobante, nc2.NumeroComprobante);
        Assert.Equal(1000m, nc1.ImporteTotal);
        Assert.Equal(1000m, nc2.ImporteTotal);

        // 4. Factura + Anulación total (devolucion_id NULL) -> migración 021 permite NC por anulación sin chocar con uq_comprobante_venta_activo
        var fact2 = await afip.EmitirFacturaVentaAsync(ventaId2);
        Assert.True(await ventaRepo.AnularVentaAsync(ventaId2, uid2, "Anulación total fiscal"));
        var ncAnul = await afip.EmitirNotaCreditoSiCorrespondeAsync(ventaId2);
        Assert.NotNull(ncAnul);
        Assert.NotEqual(fact2.ComprobanteId, ncAnul!.ComprobanteId);
        Assert.Equal(fact2.ImporteTotal, ncAnul.ImporteTotal);

        // Reintento de NC por anulación -> idempotente (misma NC)
        var ncAnulRetry = await afip.EmitirNotaCreditoVentaAsync(ventaId2);
        Assert.Equal(ncAnul.ComprobanteId, ncAnulRetry.ComprobanteId);

        var cajaRepo = new CajaRepository(_db.ConnectionString);
        await cajaRepo.CerrarAsync(cajaId1, 2000m);
        await cajaRepo.CerrarAsync(cajaId2, 1000m);
    }

    [Fact]
    public async Task Arca_RechazoFiscalDefinitivo_MarcaRechazadoYNoReintentaEnBucle()
    {
        var tag = $"rej_{Guid.NewGuid():N}"[..12];
        var (ventaId, cajaId, _, _) = await CrearVentaSimpleAsync(tag, cantidad: 1m);
        await ConfigurarFiscalAsync("HOMOLOGACION", puntoVenta: 14);

        var transport = new FakeAfipSoapTransport { RechazoForzado = "10016: Fecha de comprobante inválida" };
        var afip = CrearAfipService(transport);

        var ex = await Assert.ThrowsAsync<AfipRechazoException>(() => afip.EmitirFacturaVentaAsync(ventaId));
        Assert.Contains("10016", ex.Message);

        // Si estaba en contingencia, ProcesarPendientesAsync lo marca RECHAZADO (no vuelve a quedar PENDIENTE)
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _db.ConnectionString })
            .Build();
        var cont = new FiscalContingenciaService(cfg, afip);
        await cont.EncolarAsync(ventaId, "Corte previo");
        var (emitidos, pendientes) = await cont.ProcesarPendientesAsync();
        Assert.Equal(0, emitidos);
        Assert.Equal(0, pendientes);

        var items = await cont.ListarAsync(50);
        var item = Assert.Single(items, i => i.VentaId == ventaId);
        Assert.Equal("RECHAZADO", item.Estado);

        await new CajaRepository(_db.ConnectionString).CerrarAsync(cajaId, 2000m);
    }

    [Fact]
    public async Task Arca_ModoSimulado_NoGeneraCaeNumericoNiQrAfip()
    {
        var tag = $"sim_{Guid.NewGuid():N}"[..12];
        var (ventaId, cajaId, _, _) = await CrearVentaSimpleAsync(tag, cantidad: 1m);
        await ConfigurarFiscalAsync("SIMULADO", puntoVenta: 13);

        var afip = CrearAfipService(new FakeAfipSoapTransport());
        var res = await afip.EmitirFacturaVentaAsync(ventaId);

        Assert.Equal("SIMULADO", res.Modo);
        Assert.StartsWith("SIMULADO-", res.Cae);
        Assert.Equal(string.Empty, res.QrUrl);
        Assert.Contains("NO VÁLIDO COMO FACTURA", res.Observaciones ?? "");

        await new CajaRepository(_db.ConnectionString).CerrarAsync(cajaId, 2000m);
    }
}
