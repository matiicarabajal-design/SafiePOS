using SupermercadoERP.Api.Services;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Desktop.ViewModels;
using Xunit;

namespace SupermercadoERP.Tests;

public class OperacionPisoTests
{
    [Fact]
    public void ValidarIdentificacionReceptor_ExigeDniSobreTopeArca()
    {
        Assert.NotNull(AfipService.ValidarIdentificacionReceptor(400000m, docTipo: 99, docNro: 0, topeSinDni: 344488m));
        Assert.Null(AfipService.ValidarIdentificacionReceptor(300000m, docTipo: 99, docNro: 0, topeSinDni: 344488m));
        Assert.Null(AfipService.ValidarIdentificacionReceptor(400000m, docTipo: 96, docNro: 35111222, topeSinDni: 344488m));
        Assert.Null(AfipService.ValidarIdentificacionReceptor(999999m, docTipo: 99, docNro: 0, topeSinDni: 0m));
    }

    [Fact]
    public void CalcularImportesProporcionalesNc_MantieneCuadreExactoConRedondeos()
    {
        // Factura original: Neto 826.45 + IVA 173.55 = Total 1000.00; devolución parcial de $333.33
        var (neto, iva, exento, trib, total) = AfipService.CalcularImportesProporcionalesNc(
            origNeto: 826.45m, origIva: 173.55m, origExento: 0m, origTrib: 0m, origTotal: 1000m, montoParcial: 333.33m);

        Assert.Equal(333.33m, total);
        Assert.Equal(total, neto + iva + exento + trib);
        Assert.True(neto > 0m);
        Assert.True(iva > 0m);
    }

    [Fact]
    public void PosStatePersistenceService_GuardaYRecuperaCarritoYTicketsEnEspera()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"pos-state-test-{Guid.NewGuid():N}.json");
        try
        {
            var estado = new PosEstadoPersistido(
                UltimoNumeroTicketEspera: 3,
                CarritoActivo:
                [
                    new PosItemPersistido(10, "Yerba 1kg", 4500m, 3200m, 21m, 2m, "0")
                ],
                DescuentoTexto: "5",
                TipoDescuento: "%",
                ClienteId: 7,
                TicketsEnEspera:
                [
                    new TicketEnEsperaPersistido(
                        Numero: 2,
                        CreadoEn: new DateTime(2026, 12, 30, 12, 30, 0),
                        Items: [new PosItemPersistido(20, "Leche 1L", 1800m, 1200m, 21m, 1m, "0")],
                        DescuentoTexto: "0",
                        TipoDescuento: "$",
                        TotalEstimado: 1800m,
                        ClienteId: null)
                ]);

            PosStatePersistenceService.Guardar(estado, tempFile);
            var cargado = PosStatePersistenceService.Cargar(tempFile);

            Assert.NotNull(cargado);
            Assert.Equal(3, cargado!.UltimoNumeroTicketEspera);
            Assert.Single(cargado.CarritoActivo);
            Assert.Equal("Yerba 1kg", cargado.CarritoActivo[0].Descripcion);
            Assert.Equal(7L, cargado.ClienteId);
            Assert.Single(cargado.TicketsEnEspera);
            Assert.Equal(2, cargado.TicketsEnEspera[0].Numero);

            PosStatePersistenceService.Limpiar(tempFile);
            Assert.Null(PosStatePersistenceService.Cargar(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ConstruirHtmlFacturaA4_IncluyeLetraCaeQrYDiscriminacionFacturaA()
    {
        var venta = new VentaDetalleDto(
            Id: 42,
            SucursalId: 1,
            CajaId: 1,
            UsuarioId: 1,
            Subtotal: 12100m,
            Descuento: 0m,
            Total: 12100m,
            Estado: "COMPLETADA",
            EstadoFiscal: "FACTURADA",
            CreadoEn: DateTimeOffset.UtcNow,
            Items: [new VentaItemDetalleDto(1, "Aceite <Girasol> 1.5L", 2m, 6050m, 12100m, 0m, 0m)],
            Pagos: [new VentaPagoDetalleDto(1, "EFECTIVO", 12100m, null)],
            ClienteNombre: "Comedor Don Pedro S.R.L.");

        var fiscal = new SupermercadoERP.Desktop.Services.ConfiguracionFiscalDto(
            "Supermercado Test S.A.", "30711223346", "RESPONSABLE_INSCRIPTO", 1,
            "901-123456-7", "2020-01-01", "Av. Siempreviva 742", "HOMOLOGACION", null, false);

        var comp = new ComprobanteFiscalDto(
            Id: 5, VentaId: 42, TipoComprobanteAfip: 1, Letra: "A", PuntoVenta: 1,
            NumeroComprobante: 15, Cae: "74123456789012", CaeVencimiento: "2027-01-09",
            FechaEmision: "2026-12-30", ImporteTotal: 12100m, Modo: "HOMOLOGACION",
            Resultado: "APROBADO", QrUrl: "https://www.afip.gob.ar/fe/qr/?p=abc");

        var html = TicketService.ConstruirHtmlFacturaA4(venta, fiscal, comp);

        Assert.Contains("FACTURA", html);
        Assert.Contains("0001-00000015", html);
        Assert.Contains("74123456789012", html);
        Assert.Contains("Importe Neto Gravado", html);
        Assert.Contains("IVA 21%", html);
        Assert.Contains("Aceite &lt;Girasol&gt; 1.5L", html);
        Assert.Contains("https://www.afip.gob.ar/fe/qr/?p=abc", html);
    }

    [Fact]
    public void PagoPosItem_EtiquetaDisplay_IncluyeNombreDeTarjetaCuandoCorresponde()
    {
        var sinTarjeta = new PagoPosItem(1, "EFECTIVO", 5000m);
        var conTarjeta = new PagoPosItem(3, "CREDITO", 10000m, 4, "Visa");

        Assert.Equal("EFECTIVO", sinTarjeta.EtiquetaDisplay);
        Assert.Equal("CREDITO (Visa)", conTarjeta.EtiquetaDisplay);
    }
}
