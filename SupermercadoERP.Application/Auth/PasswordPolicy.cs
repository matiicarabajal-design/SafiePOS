using System.Text;

namespace SupermercadoERP.Application.Auth;

/// <summary>
/// Política centralizada de contraseñas de usuario y validación de secretos JWT.
/// </summary>
public static class PasswordPolicy
{
    public const int LongitudMinima = 8;
    public const int LongitudMaxima = 128;

    public const string MensajeRequisitos =
        "La contraseña debe tener al menos 8 caracteres, incluyendo al menos una letra y un número.";

    public static (bool Valida, string? Error) Validar(string? password)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(password))
            return (false, MensajeRequisitos);

        if (password.Length < LongitudMinima)
            return (false, MensajeRequisitos);

        if (password.Length > LongitudMaxima)
            return (false, $"La contraseña no puede superar los {LongitudMaxima} caracteres.");

        var tieneLetra = false;
        var tieneDigito = false;
        foreach (var ch in password)
        {
            if (char.IsLetter(ch)) tieneLetra = true;
            else if (char.IsDigit(ch)) tieneDigito = true;
        }

        if (!tieneLetra || !tieneDigito)
            return (false, MensajeRequisitos);

        return (true, null);
    }
}

public static class JwtConfigValidator
{
    public const int BytesMinimosClave = 32;

    private static readonly string[] ClavesInsegurasConocidas =
    [
        "supermercado_erp_clave_secreta_de_desarrollo_2026_muy_larga_min_32_bytes"
    ];

    private static readonly string[] MarcadoresPlaceholder =
    [
        "REEMPLAZAR",
        "CHANGE_ME",
        "CAMBIAR",
        "TU_CLAVE"
    ];

    public static void ValidarClave(string? jwtKey)
    {
        if (string.IsNullOrWhiteSpace(jwtKey))
            throw new InvalidOperationException(
                "No se encontró Jwt:Key en la configuración. Configurá Jwt__Key o server.json con una clave aleatoria de al menos 32 bytes.");

        var trimmed = jwtKey.Trim();
        if (Encoding.UTF8.GetByteCount(trimmed) < BytesMinimosClave)
            throw new InvalidOperationException(
                $"Jwt:Key es demasiado corta (mínimo {BytesMinimosClave} bytes / 256 bits para HMAC-SHA256).");

        if (ClavesInsegurasConocidas.Any(c => string.Equals(trimmed, c, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "Jwt:Key coincide con la clave filtrada anteriormente en el repositorio. Generá una clave aleatoria nueva.");

        if (MarcadoresPlaceholder.Any(m => trimmed.Contains(m, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "Jwt:Key contiene un valor de ejemplo sin reemplazar. Generá una clave aleatoria segura.");
    }
}
