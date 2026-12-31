using System.Net;
using Npgsql;
using Microsoft.AspNetCore.DataProtection;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class Fase3MulticajaQrYAlertasTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public Fase3MulticajaQrYAlertasTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private sealed class CapturingHttpHandler : HttpMessageHandler
    {
        public Uri? UltimaUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UltimaUrl = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }

    private sealed class SimpleHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public SimpleHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    [Fact]
    public async Task MercadoPagoService_UsaExternalPosIdDeTerminalSiSeInformaYSinoUsaGlobal()
    {
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var protector = new SecretProtector(new EphemeralDataProtectionProvider());
        var handler = new CapturingHttpHandler();
        var svc = new MercadoPagoService(ds, new SimpleHttpClientFactory(handler), protector);

        await svc.GuardarConfigAsync(new GuardarConfigMercadoPagoRequest(
            Habilitado: true,
            AccessToken: "APP_USR-TEST-TOKEN",
            UserId: "99887766",
            ExternalPosId: "CAJA_GLOBAL",
            ExternalStoreId: "SUC01"));

        // 1. Sin override -> usa CAJA_GLOBAL
        var rGlobal = await svc.CrearOrdenQrAsync(1500m, "Venta 1", CancellationToken.None, externalPosIdOverride: null);
        Assert.Equal("PENDIENTE", rGlobal.Estado);
        Assert.Contains("/pos/CAJA_GLOBAL/orders", handler.UltimaUrl!.ToString());

        // 2. Con override de terminal (Caja 3 en multicaja) -> usa CAJA03
        var rCaja3 = await svc.CrearOrdenQrAsync(2500m, "Venta 2", CancellationToken.None, externalPosIdOverride: "CAJA03");
        Assert.Equal("PENDIENTE", rCaja3.Estado);
        Assert.Contains("/pos/CAJA03/orders", handler.UltimaUrl!.ToString());
        Assert.Contains("CAJA03", rCaja3.Mensaje);
    }

    [Fact]
    public void TerminalConfig_PersisteMercadoPagoExternalPosIdPorCaja()
    {
        var cfg = new TerminalConfig(1, 3, "Caja 3", MercadoPagoExternalPosId: "CAJA03");
        Assert.Equal("CAJA03", cfg.MercadoPagoExternalPosId);
        Assert.Equal(3, cfg.NumeroCaja);
    }
}
