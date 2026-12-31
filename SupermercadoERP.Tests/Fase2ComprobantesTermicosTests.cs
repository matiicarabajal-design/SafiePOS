using SupermercadoERP.Desktop.Services;
using Xunit;

namespace SupermercadoERP.Tests;

public class Fase2ComprobantesTermicosTests
{
    private static readonly ConfiguracionFiscalDto FiscalProd = new(
        "Supermercado Safie S.A.", "30712345679", "RESPONSABLE_INSCRIPTO", 2,
        null, null, "Av. Corrientes 1234", "PRODUCCION", null, false);

    [Fact]
    public void SeleccionarFacturaPrincipal_IgnoraNotasDeCreditoYEligeFactura()
    {
        var comps = new List<ComprobanteFiscalDto>
        {
            new(10, 50, 8, "B", 2, 1, "75000000000002", "2027-01-10", "2026-12-31", 1000m, "PRODUCCION", "APROBADO", "https://qr/nc"),
            new(9, 50, 6, "B", 2, 15, "75000000000001", "2027-01-10", "2026-12-31", 3000m, "PRODUCCION", "APROBADO", "https://qr/fac")
        };

        var fac = TicketService.SeleccionarFacturaPrincipal(comps, 50);
        Assert.NotNull(fac);
        Assert.Equal(6, fac!.TipoComprobanteAfip);
        Assert.Equal(9, fac.Id);

        var nc = TicketService.SeleccionarNotaCredito(comps, 50, 1000m);
        Assert.NotNull(nc);
        Assert.Equal(8, nc!.TipoComprobanteAfip);
        Assert.Equal(10, nc.Id);
    }

    [Fact]
    public void ConstruirTextoArqueoCaja_IncluyeDesgloseBalanceYFirmas()
    {
        var arqueo = new ArqueoCajaDto(
            CajaId: 14, SucursalId: 1, NumeroCaja: 2, Usuario: "cajero1", Estado: "CERRADA",
            MontoInicial: 5000m, VentasEfectivo: 25000m, DevolucionesEfectivo: 1000m,
            IngresosManuales: 0m, EgresosManuales: 2000m, MontoEsperadoEfectivo: 27000m,
            MontoCierre: 26950m, Diferencia: -50m, TotalVentasNeto: 42000m,
            AbiertaEn: DateTimeOffset.UtcNow.AddHours(-8), CerradaEn: DateTimeOffset.UtcNow,
            MediosPago:
            [
                new ArqueoMedioPagoDto(1, "EFECTIVO", 25000m, 1000m, 24000m),
                new ArqueoMedioPagoDto(2, "DEBITO", 18000m, 0m, 18000m)
            ],
            Movimientos:
            [
                new MovimientoCajaDto(1, 14, "cajero1", "EGRESO", "RETIRO", 2000m, "Retiro caja fuerte", DateTimeOffset.UtcNow)
            ],
            CobrosCuentaCorrienteEfectivo: 0m
        );

        var txt = TicketService.ConstruirTextoArqueoCaja(arqueo, 42, "SafiePOS", FiscalProd);
        Assert.Contains("CIERRE DE TURNO / ARQUEO (Z)", txt);
        Assert.Contains("Caja #14 | Terminal #2", txt);
        Assert.Contains("ESPERADO EFECTIVO", txt);
        Assert.Contains("CONTADO AL CIERRE", txt);
        Assert.Contains("DIFERENCIA", txt);
        Assert.Contains("DEBITO", txt);
        Assert.Contains("Firma Cajero", txt);
        Assert.Contains("Firma Superv", txt);
    }

    [Fact]
    public void ConstruirTextoReciboCuentaCorriente_IncluyeSaldosYCliente()
    {
        var cli = new ClienteDto(7, "Almacen Don Pepe", "20111222334", null, null, null, 100000m, 15000m, true, DateTimeOffset.UtcNow);
        var mov = new MovimientoCuentaCorrienteDto(99, 7, null, 14, "sup1", "EFECTIVO", "PAGO", 10000m, 25000m, 15000m, "Abono semanal", DateTimeOffset.UtcNow);

        var txt = TicketService.ConstruirTextoReciboCuentaCorriente(cli, mov, 42, "SafiePOS", FiscalProd);
        Assert.Contains("RECIBO DE CUENTA CORRIENTE", txt);
        Assert.Contains("Almacen Don Pepe", txt);
        Assert.Contains("Saldo anterior", txt);
        Assert.Contains("SALDO ACTUAL", txt);
        Assert.Contains("DOCUMENTO NO VALIDO COMO FACTURA", txt);
    }

    [Fact]
    public void ConstruirTextoDevolucionNotaCredito_RespetaItemsDevueltosYModoSimulado()
    {
        var venta = new VentaDetalleDto(
            55, 1, 1, 1, 3000m, 0m, 3000m, "COMPLETADA", "FACTURADA", DateTimeOffset.UtcNow,
            [new VentaItemDetalleDto(1, "Producto A", 3m, 1000m, 3000m, 0m, 1m)],
            [new VentaPagoDetalleDto(2, "DEBITO", 3000m, "CUP-1")]);

        var dev = new DevolucionResumenDto(
            12, 55, 1, "sup1", "DEBITO", 1000m, "Envase roto", DateTimeOffset.UtcNow,
            [new DevolucionItemDetalleDto(1, "Producto A", 1m, 1000m, 1000m)],
            ReferenciaReversa: "REV-POSNET-55");

        var ncSim = new ComprobanteFiscalDto(
            20, 55, 8, "B", 2, 3, "SIMULADO-20261231", "2027-01-10", "2026-12-31", 1000m, "SIMULADO", "APROBADO", "");

        var txtSim = TicketService.ConstruirTextoDevolucionNotaCredito(venta, dev, 42, "SafiePOS", FiscalProd, ncSim);
        Assert.Contains("DOCUMENTO NO VALIDO COMO FACTURA", txtSim);
        Assert.Contains("NC SIMULADA (X)", txtSim);
        Assert.Contains("REV-POSNET-55", txtSim);
        Assert.Contains("Producto A", txtSim);

        var ncProd = ncSim with { Modo = "PRODUCCION", Cae = "75123456789012" };
        var txtProd = TicketService.ConstruirTextoDevolucionNotaCredito(venta, dev, 42, "SafiePOS", FiscalProd, ncProd);
        Assert.Contains("NOTA DE CREDITO B 0002-00000003", txtProd);
        Assert.Contains("75123456789012", txtProd);
        Assert.Contains("Comprobante Autorizado ARCA", txtProd);
    }
}
