using System;
using System.Globalization;

namespace SupermercadoERP.Desktop.Services;

public record ResultadoEscaneoPos(
    string CodigoBusqueda,
    decimal? CantidadOverride,
    decimal? ImporteOverride,
    bool EsEtiquetaBalanza,
    string? CodigoAlternativo = null
);

public static class BalanzaParser
{
    /// <summary>
    /// Interpreta entradas del lector/teclado en POS:
    /// - "3*7790001001234" -> cantidad 3, código 7790001001234
    /// - EAN-13 prefijos 20, 22-24: Prefijo(2) + PLU(5) + PesoEnGramos(5) + DV(1) -> kg = gramos / 1000
    /// - EAN-13 prefijos 21, 25-29: Prefijo(2) + PLU(5) + ImporteEnCentavos(5) + DV(1) -> importe = centavos / 100
    /// </summary>
    public static ResultadoEscaneoPos Parsear(string input)
    {
        var limpio = (input ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(limpio))
            return new ResultadoEscaneoPos(string.Empty, null, null, false);

        // Formato rápido teclado-first: "3*779..." o "0.5*101"
        var idxAsterisco = limpio.IndexOf('*');
        if (idxAsterisco > 0 && idxAsterisco < limpio.Length - 1)
        {
            var cantStr = limpio[..idxAsterisco].Replace(',', '.');
            var codStr = limpio[(idxAsterisco + 1)..].Trim();
            if (decimal.TryParse(cantStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var cant) && cant > 0)
                return new ResultadoEscaneoPos(codStr, cant, null, false);
        }

        // EAN-13 pesable de balanza (13 dígitos numéricos con dígito verificador válido)
        if (limpio.Length == 13 && EsSoloDigitos(limpio) && ValidarEan13(limpio))
        {
            var prefijo = int.Parse(limpio[..2], CultureInfo.InvariantCulture);
            if (prefijo is >= 20 and <= 29)
            {
                var pluRaw = limpio.Substring(2, 5);
                var pluSinCeros = pluRaw.TrimStart('0');
                if (string.IsNullOrEmpty(pluSinCeros)) pluSinCeros = "0";
                var alt = pluRaw != pluSinCeros ? pluRaw : null;
                var valorStr = limpio.Substring(7, 5);

                var esPeso = prefijo is 20 or 22 or 23 or 24;
                if (esPeso && int.TryParse(valorStr, out var gramos) && gramos > 0)
                    return new ResultadoEscaneoPos(pluSinCeros, Math.Round(gramos / 1000m, 3), null, true, alt);

                var esImporte = prefijo is 21 or >= 25 and <= 29;
                if (esImporte && int.TryParse(valorStr, out var centavos) && centavos > 0)
                    return new ResultadoEscaneoPos(pluSinCeros, null, Math.Round(centavos / 100m, 2), true, alt);
            }
        }

        return new ResultadoEscaneoPos(limpio, null, null, false);
    }

    public static bool ValidarEan13(string codigo)
    {
        if (codigo.Length != 13 || !EsSoloDigitos(codigo))
            return false;

        int suma = 0;
        for (int i = 0; i < 12; i++)
        {
            int d = codigo[i] - '0';
            suma += (i % 2 == 0) ? d : d * 3;
        }

        int dvEsperado = (10 - (suma % 10)) % 10;
        return (codigo[12] - '0') == dvEsperado;
    }

    private static bool EsSoloDigitos(string s)
    {
        foreach (var c in s)
            if (c < '0' || c > '9') return false;
        return true;
    }
}
