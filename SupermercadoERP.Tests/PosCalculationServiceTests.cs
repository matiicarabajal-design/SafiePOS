using SupermercadoERP.Desktop.Services;
using Xunit;

namespace SupermercadoERP.Tests;

public class PosCalculationServiceTests
{
    [Theory]
    [InlineData(1000, 0, 1000)]
    [InlineData(1000, 15, 1150)]
    [InlineData(1000, -10, 900)]
    [InlineData(100, -150, 0)]
    public void CalcularPrecioConLista_AplicaAjusteYClampeaCero(decimal precioBase, decimal ajuste, decimal esperado)
    {
        Assert.Equal(esperado, PosCalculationService.CalcularPrecioConLista(precioBase, ajuste));
    }

    [Fact]
    public void CalcularDescuentoGeneral_PorcentajeYMontoFijo_RespetaTopeSubtotal()
    {
        Assert.Equal(150m, PosCalculationService.CalcularDescuentoGeneral(1000m, 15m, esPorcentaje: true));
        Assert.Equal(200m, PosCalculationService.CalcularDescuentoGeneral(1000m, 200m, esPorcentaje: false));
        Assert.Equal(1000m, PosCalculationService.CalcularDescuentoGeneral(1000m, 1500m, esPorcentaje: false));
        Assert.Equal(0m, PosCalculationService.CalcularDescuentoGeneral(1000m, -50m, esPorcentaje: false));
    }

    [Fact]
    public void CalcularVuelto_CalculaCorrectamenteYSinNegativos()
    {
        Assert.Equal(250.50m, PosCalculationService.CalcularVuelto(1000m, 749.50m));
        Assert.Equal(0m, PosCalculationService.CalcularVuelto(500m, 749.50m));
    }

    [Fact]
    public void CalcularDescuentoPromocion_Nxm_3x2Y2x1()
    {
        // Lleva 3 paga 2: llevando 6 unidades de $500 => 2 gratis = $1000
        var desc3x2 = PosCalculationService.CalcularDescuentoPromocion("NXM", 6m, 500m, 3m, 3, 2, 0m);
        Assert.Equal(1000m, desc3x2);

        // Lleva 2 paga 1: llevando 3 unidades de $400 => 1 grupo completo => 1 gratis = $400
        var desc2x1 = PosCalculationService.CalcularDescuentoPromocion("NXM", 3m, 400m, 2m, 2, 1, 0m);
        Assert.Equal(400m, desc2x1);
    }

    [Fact]
    public void CalcularDescuentoPromocion_PorcentajeVolumen_SoloAplicaDesdeCantidadMinima()
    {
        Assert.Equal(0m, PosCalculationService.CalcularDescuentoPromocion("PORCENTAJE_VOLUMEN", 2m, 1000m, 3m, null, null, 15m));
        Assert.Equal(450m, PosCalculationService.CalcularDescuentoPromocion("PORCENTAJE_VOLUMEN", 3m, 1000m, 3m, null, null, 15m));
    }

    [Fact]
    public void EstaPromocionVigente_ValidaRangoYEstado()
    {
        var hoy = new DateOnly(2026, 6, 15);
        Assert.True(PosCalculationService.EstaPromocionVigente(true, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), hoy));
        Assert.False(PosCalculationService.EstaPromocionVigente(false, null, null, hoy));
        Assert.False(PosCalculationService.EstaPromocionVigente(true, new DateOnly(2026, 6, 16), null, hoy));
        Assert.False(PosCalculationService.EstaPromocionVigente(true, null, new DateOnly(2026, 6, 14), hoy));
    }

    [Fact]
    public void CalcularTotalBilletes_SumaTodasLasDenominacionesEIgnoraNegativos()
    {
        var total = PosCalculationService.CalcularTotalBilletes(1, 2, 3, 1, 2, 1, 5, 50.25m);
        // 20000 + 20000 + 6000 + 1000 + 1000 + 200 + 500 + 50.25 = 48750.25
        Assert.Equal(48750.25m, total);

        Assert.Equal(0m, PosCalculationService.CalcularTotalBilletes(-1, -1, 0, 0, 0, 0, 0, -10m));
    }

    [Fact]
    public void SuperaTopeDescuentoCajero_DetectaExcesoGeneralOPorItem()
    {
        Assert.False(PosCalculationService.SuperaTopeDescuentoCajero(1000m, 100m, [(1000m, 0m)]));
        Assert.True(PosCalculationService.SuperaTopeDescuentoCajero(1000m, 100.01m, [(1000m, 0m)]));
        Assert.True(PosCalculationService.SuperaTopeDescuentoCajero(1000m, 0m, [(500m, 60m), (500m, 0m)]));
    }
}
