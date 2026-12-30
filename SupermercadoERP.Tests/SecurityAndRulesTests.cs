using Microsoft.AspNetCore.DataProtection;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Tarjetas;
using SupermercadoERP.Desktop.Services;
using System.Net;
using System.Text;
using Xunit;

namespace SupermercadoERP.Tests;

public class SecurityAndRulesTests
{
    [Fact]
    public void SupervisorTokenService_EsDeUnSoloUsoYValidaCajero()
    {
        var svc = new SupervisorTokenService();
        var token = svc.Emitir(cajeroId: 10, supervisorId: 1, supervisorUser: "admin");

        Assert.False(string.IsNullOrWhiteSpace(token));
        // Otro cajero no puede usar el token
        Assert.False(svc.ValidarYConsumir(token, cajeroId: 99, out _));
        // Token ya fue consumido por el intento fallido de otro cajero -> re-emitir para test positivo
        var token2 = svc.Emitir(cajeroId: 10, supervisorId: 1, supervisorUser: "admin");
        Assert.True(svc.ValidarYConsumir(token2, cajeroId: 10, out var sup));
        Assert.Equal("admin", sup);
        // Replay rechazado
        Assert.False(svc.ValidarYConsumir(token2, cajeroId: 10, out _));
    }

    [Fact]
    public void SecretProtector_CifraYDescifraConCompatibilidadLegada()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = new SecretProtector(provider);

        var cifrado = protector.Protect("MiPasswordPfxSuperSecreta!2026");
        Assert.NotNull(cifrado);
        Assert.True(SecretProtector.EstaCifrado(cifrado));
        Assert.DoesNotContain("MiPasswordPfxSuperSecreta", cifrado);

        // Idempotente si se vuelve a proteger
        Assert.Equal(cifrado, protector.Protect(cifrado));

        // Round-trip
        Assert.Equal("MiPasswordPfxSuperSecreta!2026", protector.Unprotect(cifrado));

        // Compatibilidad con valor legado sin cifrar
        Assert.Equal("clave_vieja_plana", protector.Unprotect("clave_vieja_plana"));
        Assert.Null(protector.Protect("   "));
        Assert.Null(protector.Unprotect(null));
    }

    [Theory]
    [InlineData("TODOS", 2026, 12, 30, true)] // Miércoles
    [InlineData("LUN,MIE,VIE", 2026, 12, 30, true)] // Miércoles
    [InlineData("LUN,MAR,JUE", 2026, 12, 30, false)] // Miércoles no incluido
    [InlineData("sab, dom", 2026, 12, 27, true)] // Domingo
    [InlineData("", 2026, 12, 30, true)]
    public void TarjetaRules_AplicaEnFecha_EvaluaDiasVigencia(
        string dias, int year, int month, int day, bool esperado)
    {
        var fecha = new DateTime(year, month, day);
        Assert.Equal(esperado, TarjetaRules.AplicaEnFecha(dias, fecha));
    }

    [Fact]
    public async Task ExtraerMensajeErrorAsync_ParseaProblemDetailsYJsonYMantienTextoPlano()
    {
        var respProblem = new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"title":"Conflicto","detail":"Stock insuficiente","mensaje":"Stock insuficiente"}""", Encoding.UTF8, "application/problem+json")
        };
        Assert.Equal("Stock insuficiente", await ApiService.ExtraerMensajeErrorAsync(respProblem));

        var respError = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"Fecha inválida"}""", Encoding.UTF8, "application/json")
        };
        Assert.Equal("Fecha inválida", await ApiService.ExtraerMensajeErrorAsync(respError));

        var respQuoted = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("\"La venta debe tener al menos un producto.\"", Encoding.UTF8, "application/json")
        };
        Assert.Equal("La venta debe tener al menos un producto.", await ApiService.ExtraerMensajeErrorAsync(respQuoted));
    }

    [Fact]
    public async Task ApiService_Maneja204NoContentSinLanzarJsonException()
    {
        using var resp204 = new HttpResponseMessage(HttpStatusCode.NoContent)
        {
            Content = new StringContent(string.Empty)
        };
        var msg = await ApiService.ExtraerMensajeErrorAsync(resp204);
        Assert.Contains("204", msg);
    }
}
