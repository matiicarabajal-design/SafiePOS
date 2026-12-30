using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

/// <summary>
/// Lectura de balanzas comerciales por puerto serie RS-232 / USB-Serial (Systel, Kretz, Moretti, Toledo)
/// sin dependencias nativas externas.
/// </summary>
public static partial class BalanzaSerialService
{
    [GeneratedRegex(@"([+-]?\d+(?:[.,]\d+)?)\s*(kg|g|gr)?", RegexOptions.IgnoreCase)]
    private static partial Regex PesoRegex();

    /// <summary>
    /// Interpreta tramas estándar de balanzas:
    /// - Systel: "ST,GS,+001.250kg"
    /// - Kretz: "001.250" o "P:01.250"
    /// - Moretti / Toledo: "W:1,250kg" o "1250g"
    /// Devuelve peso en kilogramos redondeado a 3 decimales, o null si no es válido.
    /// </summary>
    public static decimal? ParsearTramaPeso(string? trama)
    {
        if (string.IsNullOrWhiteSpace(trama))
            return null;

        // Ignorar explícitamente tramas inestables ("US,..." en protocolo Systel)
        var upper = trama.Trim().ToUpperInvariant();
        if (upper.StartsWith("US,", StringComparison.Ordinal))
            return null;

        var m = PesoRegex().Match(trama);
        if (!m.Success)
            return null;

        var numStr = m.Groups[1].Value.Replace(',', '.');
        if (!decimal.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var valor) || valor <= 0m)
            return null;

        var unidad = m.Groups[2].Value.ToLowerInvariant();
        if (unidad is "g" or "gr")
            valor /= 1000m;

        return Math.Round(valor, 3, MidpointRounding.AwayFromZero);
    }

    public static async Task<(bool Ok, decimal PesoKg, string Mensaje)> LeerPesoAsync(
        string puerto, int baudRate = 9600, int timeoutMs = 2500)
    {
        if (string.IsNullOrWhiteSpace(puerto))
            return (false, 0m, "Configurá el puerto de la balanza en Mantenimiento → Terminal e Impresora (ej: /dev/ttyUSB0 o COM3).");

        var dev = puerto.Trim();
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                if (!File.Exists(dev))
                    return (false, 0m, $"No se encontró el dispositivo serie '{dev}'.");

                ConfigurarPuertoUnix(dev, baudRate);
            }

            var path = OperatingSystem.IsWindows() && !dev.StartsWith(@"\\.\", StringComparison.Ordinal)
                ? @"\\.\" + dev
                : dev;

            using var cts = new CancellationTokenSource(timeoutMs);
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 256, useAsync: true);

            // Enviar comando estándar de pedido de peso (ENQ 0x05 / 'W') para balanzas por demanda
            try
            {
                await fs.WriteAsync(new byte[] { 0x05 }, cts.Token);
                await fs.FlushAsync(cts.Token);
            }
            catch { /* Algunas balanzas transmiten en flujo continuo y solo son lectura */ }

            var buffer = new byte[128];
            var sb = new StringBuilder();
            while (!cts.IsCancellationRequested)
            {
                var read = await fs.ReadAsync(buffer, cts.Token);
                if (read <= 0) break;

                sb.Append(Encoding.ASCII.GetString(buffer, 0, read));
                var texto = sb.ToString();
                if (texto.Contains('\n') || texto.Contains('\r') || texto.Length >= 24)
                {
                    var peso = ParsearTramaPeso(texto);
                    if (peso.HasValue)
                        return (true, peso.Value, $"Peso leído: {peso.Value:0.000} kg");
                }
            }

            var finalPeso = ParsearTramaPeso(sb.ToString());
            return finalPeso.HasValue
                ? (true, finalPeso.Value, $"Peso leído: {finalPeso.Value:0.000} kg")
                : (false, 0m, "No se recibió un peso estable desde la balanza.");
        }
        catch (OperationCanceledException)
        {
            return (false, 0m, $"Tiempo agotado leyendo la balanza en '{dev}'. Verificá que esté encendida y conectada.");
        }
        catch (Exception ex)
        {
            return (false, 0m, $"Error leyendo balanza ({dev}): {ex.Message}");
        }
    }

    private static void ConfigurarPuertoUnix(string device, int baudRate)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "stty",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-F");
            psi.ArgumentList.Add(device);
            psi.ArgumentList.Add(baudRate.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("raw");
            psi.ArgumentList.Add("-echo");
            psi.ArgumentList.Add("min");
            psi.ArgumentList.Add("0");
            psi.ArgumentList.Add("time");
            psi.ArgumentList.Add("10");

            using var proc = Process.Start(psi);
            proc?.WaitForExit(2000);
        }
        catch { }
    }
}
