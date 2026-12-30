using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Infrastructure.Repositories;
using Xunit;

namespace SupermercadoERP.Tests;

public class BalanzaParserTests
{
    [Fact]
    public void Parsear_MultiplicadorTecladoEntero_ExtraeCantidadYCodigo()
    {
        var res = BalanzaParser.Parsear("3*7790001001234");

        Assert.Equal("7790001001234", res.CodigoBusqueda);
        Assert.Equal(3m, res.CantidadOverride);
        Assert.Null(res.ImporteOverride);
        Assert.False(res.EsEtiquetaBalanza);
    }

    [Fact]
    public void Parsear_MultiplicadorDecimalConComa_ExtraeCantidadDecimal()
    {
        var res = BalanzaParser.Parsear("0,5*101");

        Assert.Equal("101", res.CodigoBusqueda);
        Assert.Equal(0.5m, res.CantidadOverride);
        Assert.False(res.EsEtiquetaBalanza);
    }

    [Fact]
    public void Parsear_EtiquetaBalanzaPeso_CalculaKilogramosYPlu()
    {
        // Prefijo 20 (peso) + PLU 00123 + 01500 gramos (1.500 kg)
        var base12 = "200012301500";
        var ean13 = base12 + RecepcionRepository.CalcularDigitoEan13(base12);

        var res = BalanzaParser.Parsear(ean13);

        Assert.True(res.EsEtiquetaBalanza);
        Assert.Equal("123", res.CodigoBusqueda);
        Assert.Equal("00123", res.CodigoAlternativo);
        Assert.Equal(1.5m, res.CantidadOverride);
        Assert.Null(res.ImporteOverride);
    }

    [Fact]
    public void Parsear_EtiquetaBalanzaImporte_CalculaPesosYPlu()
    {
        // Prefijo 21 (importe) + PLU 00045 + 12550 centavos ($125.50)
        var base12 = "210004512550";
        var ean13 = base12 + RecepcionRepository.CalcularDigitoEan13(base12);

        var res = BalanzaParser.Parsear(ean13);

        Assert.True(res.EsEtiquetaBalanza);
        Assert.Equal("45", res.CodigoBusqueda);
        Assert.Null(res.CantidadOverride);
        Assert.Equal(125.50m, res.ImporteOverride);
    }

    [Fact]
    public void Parsear_Ean13ConDigitoVerificadorInvalido_NoInterpretaComoBalanza()
    {
        var base12 = "200012301500";
        var dvCorrecto = RecepcionRepository.CalcularDigitoEan13(base12);
        var dvIncorrecto = (dvCorrecto + 1) % 10;
        var eanInvalido = base12 + dvIncorrecto;

        var res = BalanzaParser.Parsear(eanInvalido);

        Assert.False(res.EsEtiquetaBalanza);
        Assert.Equal(eanInvalido, res.CodigoBusqueda);
        Assert.Null(res.CantidadOverride);
    }

    [Fact]
    public void CalcularDigitoEan13_GeneraCodigoValidoParaBalanzaParser()
    {
        var base12 = "200123456789";
        var ean13 = base12 + RecepcionRepository.CalcularDigitoEan13(base12);

        Assert.True(BalanzaParser.ValidarEan13(ean13));
    }
}
