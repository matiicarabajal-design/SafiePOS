using System.Text;
using System.Text.Json;
using SupermercadoERP.Api.Services;
using Xunit;

namespace SupermercadoERP.Tests;

public class AfipServiceTests
{
    [Theory]
    [InlineData("RESPONSABLE_INSCRIPTO", "RESPONSABLE_INSCRIPTO", false, 1, "A")]
    [InlineData("RESPONSABLE_INSCRIPTO", "RESPONSABLE_INSCRIPTO", true, 3, "A")]
    [InlineData("RESPONSABLE_INSCRIPTO", "CONSUMIDOR_FINAL", false, 6, "B")]
    [InlineData("RESPONSABLE_INSCRIPTO", "MONOTRIBUTO", false, 6, "B")]
    [InlineData("RESPONSABLE_INSCRIPTO", "CONSUMIDOR_FINAL", true, 8, "B")]
    [InlineData("MONOTRIBUTO", "RESPONSABLE_INSCRIPTO", false, 11, "C")]
    [InlineData("MONOTRIBUTO", "CONSUMIDOR_FINAL", true, 13, "C")]
    [InlineData("EXENTO", "CONSUMIDOR_FINAL", false, 11, "C")]
    public void ResolverTipoComprobante_RetornaCodigoYLetraCorrectos(
        string emisor, string receptor, bool esNc, short tipoEsperado, string letraEsperada)
    {
        var (tipo, letra) = AfipService.ResolverTipoComprobante(emisor, receptor, esNc);

        Assert.Equal(tipoEsperado, tipo);
        Assert.Equal(letraEsperada, letra);
    }

    [Theory]
    [InlineData("RESPONSABLE_INSCRIPTO", 1)]
    [InlineData("EXENTO", 4)]
    [InlineData("CONSUMIDOR_FINAL", 5)]
    [InlineData("MONOTRIBUTO", 6)]
    [InlineData("DESCONOCIDA", 5)]
    public void ResolverCondicionIvaReceptorId_MapeaCodigosAfip(string condicion, int esperado)
    {
        Assert.Equal(esperado, AfipService.ResolverCondicionIvaReceptorId(condicion));
    }

    [Fact]
    public void GenerarQrUrlAfip_GeneraUrlConPayloadJsonBase64Valido()
    {
        var url = AfipService.GenerarQrUrlAfip(
            cuitEmisor: 20123456789,
            puntoVenta: 4,
            tipoCmp: 6,
            nroCmp: 1234,
            importeTotal: 15499.95m,
            tipoDocRec: 96,
            nroDocRec: 35111222,
            cae: "74123456789012",
            fecha: new DateOnly(2026, 12, 30));

        Assert.StartsWith("https://www.afip.gob.ar/fe/qr/?p=", url);
        var b64 = url["https://www.afip.gob.ar/fe/qr/?p=".Length..];
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("ver").GetInt32());
        Assert.Equal("2026-12-30", root.GetProperty("fecha").GetString());
        Assert.Equal(20123456789L, root.GetProperty("cuit").GetInt64());
        Assert.Equal(4, root.GetProperty("ptoVta").GetInt32());
        Assert.Equal(6, root.GetProperty("tipoCmp").GetInt32());
        Assert.Equal(1234L, root.GetProperty("nroCmp").GetInt64());
        Assert.Equal(15499.95m, root.GetProperty("importe").GetDecimal());
        Assert.Equal("PES", root.GetProperty("moneda").GetString());
        Assert.Equal(74123456789012L, root.GetProperty("codAut").GetInt64());
    }
}
