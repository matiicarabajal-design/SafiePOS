namespace SupermercadoERP.Desktop.Services;

/// <summary>
/// Validación en cliente alineada con SupermercadoERP.Application.Auth.PasswordPolicy.
/// </summary>
public static class PasswordPolicyHelper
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
