using Microsoft.AspNetCore.DataProtection;

namespace SupermercadoERP.Api.Services;

/// <summary>
/// Protege secretos sensibles en reposo (por ejemplo la contraseña del certificado PFX de ARCA/AFIP)
/// usando ASP.NET Core Data Protection, con compatibilidad hacia atrás para valores legados sin cifrar.
/// </summary>
public sealed class SecretProtector
{
    private const string Prefix = "enc:v1:";
    private readonly IDataProtector _protector;

    public SecretProtector(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("SupermercadoERP.Secrets.FiscalPfxPassword.v1");
    }

    public string? Protect(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
            return null;

        if (plaintext.StartsWith(Prefix, StringComparison.Ordinal))
            return plaintext;

        return Prefix + _protector.Protect(plaintext);
    }

    public string? Unprotect(string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue))
            return null;

        if (!storedValue.StartsWith(Prefix, StringComparison.Ordinal))
            return storedValue; // Compatibilidad con valores previos en texto plano

        var payload = storedValue[Prefix.Length..];
        return _protector.Unprotect(payload);
    }

    public static bool EstaCifrado(string? value)
        => !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);
}
