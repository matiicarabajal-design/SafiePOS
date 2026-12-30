using Microsoft.AspNetCore.DataProtection;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Auth;
using SupermercadoERP.Application.Tarjetas;
using SupermercadoERP.Desktop.Services;
using System.Net;
using System.Text;
using System.Text.Json;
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

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("       ", false)]
    [InlineData("1234", false)]
    [InlineData("abc1234", false)]       // 7 caracteres (< 8)
    [InlineData("12345678", false)]      // solo números
    [InlineData("abcdefgh", false)]      // solo letras
    [InlineData("Caja2026", true)]       // 8 caracteres con letra y número
    [InlineData("Super#2026!Pos", true)] // contraseña fuerte
    public void PasswordPolicy_Y_DesktopHelper_ExigenMinimo8ConLetrasYNumeros(string? password, bool esperado)
    {
        var (validaApi, errApi) = PasswordPolicy.Validar(password);
        var (validaDesktop, errDesktop) = PasswordPolicyHelper.Validar(password);

        Assert.Equal(esperado, validaApi);
        Assert.Equal(esperado, validaDesktop);
        if (esperado)
        {
            Assert.Null(errApi);
            Assert.Null(errDesktop);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(errApi));
            Assert.Equal(errApi, errDesktop);
        }
    }

    [Fact]
    public void PasswordPolicy_RechazaContrasenasMayoresALongitudMaxima()
    {
        var demasiadoLarga = "A1" + new string('x', PasswordPolicy.LongitudMaxima);
        Assert.False(PasswordPolicy.Validar(demasiadoLarga).Valida);
        Assert.False(PasswordPolicyHelper.Validar(demasiadoLarga).Valida);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("demasiado_corta_12345")]
    [InlineData("supermercado_erp_clave_secreta_de_desarrollo_2026_muy_larga_min_32_bytes")]
    [InlineData("REEMPLAZAR_CON_CLAVE_ALEATORIA_MINIMO_32_BYTES_BASE64")]
    public void JwtConfigValidator_RechazaClavesDebilesFiltradasOPlaceholder(string? claveInvalida)
    {
        Assert.Throws<InvalidOperationException>(() => JwtConfigValidator.ValidarClave(claveInvalida));
    }

    [Fact]
    public void JwtConfigValidator_AceptaClaveAleatoriaFuerteDe32BytesOMas()
    {
        var claveFuerte = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
        var ex = Record.Exception(() => JwtConfigValidator.ValidarClave(claveFuerte));
        Assert.Null(ex);
    }

    [Fact]
    public void AppSettingsJson_NoContieneContrasenasNiClaveJwt()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var appSettingsPath = Path.Combine(repoRoot, "SupermercadoERP.Api", "appsettings.json");
        Assert.True(File.Exists(appSettingsPath), $"No se encontró {appSettingsPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        Assert.False(doc.RootElement.TryGetProperty("ConnectionStrings", out _),
            "appsettings.json no debe contener ConnectionStrings.");

        if (doc.RootElement.TryGetProperty("Jwt", out var jwt))
        {
            Assert.False(jwt.TryGetProperty("Key", out _),
                "appsettings.json no debe contener Jwt:Key.");
        }

        var examplePath = Path.Combine(repoRoot, "SupermercadoERP.Api", "appsettings.Development.example.json");
        Assert.True(File.Exists(examplePath), $"No se encontró {examplePath}");
        var exampleContent = File.ReadAllText(examplePath);
        Assert.DoesNotContain("1298", exampleContent);
        Assert.DoesNotContain("supermercado_erp_clave_secreta_de_desarrollo_2026", exampleContent);
    }
}
