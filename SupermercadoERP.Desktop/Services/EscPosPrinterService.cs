using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public static class EscPosPrinterService
{
    // Comandos ESC/POS estándar
    private static readonly byte[] CmdInit = [0x1B, 0x40];
    private static readonly byte[] CmdCodePageWpc1252 = [0x1B, 0x74, 0x10];
    private static readonly byte[] CmdAlignLeft = [0x1B, 0x61, 0x00];
    private static readonly byte[] CmdAlignCenter = [0x1B, 0x61, 0x01];
    private static readonly byte[] CmdCut = [0x1D, 0x56, 0x42, 0x00];
    private static readonly byte[] CmdAbrirCajon = [0x1B, 0x70, 0x00, 0x19, 0xFA];

    public static byte[] ConstruirQrBytes(string contenido, byte tamanoModulo = 5)
    {
        if (string.IsNullOrWhiteSpace(contenido))
            return [];

        var data = Encoding.UTF8.GetBytes(contenido.Trim());
        var storeLen = data.Length + 3;
        var pL = (byte)(storeLen % 256);
        var pH = (byte)(storeLen / 256);

        var buf = new List<byte>();
        buf.AddRange(CmdAlignCenter);
        // Modelo 2
        buf.AddRange(new byte[] { 0x1D, 0x28, 0x6B, 0x04, 0x00, 0x31, 0x41, 0x32, 0x00 });
        // Tamaño de módulo (3 a 8; 4 ideal para 58mm, 5 para 80mm)
        buf.AddRange(new byte[] { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x43, tamanoModulo });
        // Nivel de corrección de errores M (49 = 0x31)
        buf.AddRange(new byte[] { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x45, 0x31 });
        // Guardar datos en buffer QR
        buf.AddRange(new byte[] { 0x1D, 0x28, 0x6B, pL, pH, 0x31, 0x50, 0x30 });
        buf.AddRange(data);
        // Imprimir QR
        buf.AddRange(new byte[] { 0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x51, 0x30 });
        buf.AddRange(CmdAlignLeft);
        return buf.ToArray();
    }

    public static byte[] ConstruirTicketBytes(
        string textoTicket, bool abrirCajon, string? qrUrl = null, int anchoChars = 42)
    {
        var buf = new List<byte>();
        buf.AddRange(CmdInit);
        buf.AddRange(CmdCodePageWpc1252);
        if (abrirCajon) buf.AddRange(CmdAbrirCajon);

        buf.AddRange(CmdAlignLeft);
        var enc = Encoding.Latin1;
        buf.AddRange(enc.GetBytes(textoTicket.Replace("\r\n", "\n")));

        if (!string.IsNullOrWhiteSpace(qrUrl))
        {
            byte modulo = anchoChars <= 34 ? (byte)4 : (byte)5;
            buf.AddRange(enc.GetBytes("\n"));
            buf.AddRange(ConstruirQrBytes(qrUrl, modulo));
            buf.AddRange(enc.GetBytes("\n"));
        }

        buf.AddRange(enc.GetBytes("\n\n\n"));
        buf.AddRange(CmdCut);
        return buf.ToArray();
    }

    public static async Task<(bool Ok, string Mensaje)> ImprimirTicketAsync(
        TerminalConfig cfg, string textoTicket, bool abrirCajon, string? qrUrl = null)
    {
        var bytes = ConstruirTicketBytes(textoTicket, abrirCajon, qrUrl, cfg.AnchoTicketChars);
        var preview = string.IsNullOrWhiteSpace(qrUrl)
            ? textoTicket
            : $"{textoTicket}\n[QR ARCA]: {qrUrl}\n";
        return await EnviarRawAsync(cfg, bytes, preview, "ticket");
    }

    public static async Task<(bool Ok, string Mensaje)> AbrirCajonAsync(TerminalConfig cfg)
    {
        var bytes = new List<byte>();
        bytes.AddRange(CmdInit);
        bytes.AddRange(CmdAbrirCajon);
        return await EnviarRawAsync(cfg, bytes.ToArray(), "[PULSO APERTURA CAJON ESC/POS]", "cajon");
    }

    private static async Task<(bool Ok, string Mensaje)> EnviarRawAsync(
        TerminalConfig cfg, byte[] payload, string previewTexto, string prefijoArchivo)
    {
        var modo = (cfg.ImpresoraModo ?? "ARCHIVO").Trim().ToUpperInvariant();
        var destino = (cfg.ImpresoraDestino ?? string.Empty).Trim();

        try
        {
            if (modo == "TCP")
            {
                if (string.IsNullOrWhiteSpace(destino))
                    return (false, "Configurá ImpresoraDestino (ej: 192.168.1.50:9100) en terminal.json.");

                var partes = destino.Split(':');
                var host = partes[0];
                var puerto = partes.Length > 1 && int.TryParse(partes[1], out var p) ? p : 9100;

                using var client = new TcpClient();
                await client.ConnectAsync(host, puerto);
                await using var stream = client.GetStream();
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
                return (true, $"Enviado a impresora TCP {host}:{puerto}.");
            }

            if (modo == "DISPOSITIVO")
            {
                if (string.IsNullOrWhiteSpace(destino))
                    return (false, "Configurá ImpresoraDestino (ej: /dev/usb/lp0 o \\\\PC\\Termica) en terminal.json.");

                await File.WriteAllBytesAsync(destino, payload);
                return (true, $"Enviado a impresora {destino}.");
            }

            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SupermercadoERP", "tickets");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var rutaTxt = Path.Combine(dir, $"{prefijoArchivo}_{stamp}.txt");
            var rutaBin = Path.Combine(dir, $"{prefijoArchivo}_{stamp}.escpos");
            await File.WriteAllTextAsync(rutaTxt, previewTexto, Encoding.UTF8);
            await File.WriteAllBytesAsync(rutaBin, payload);
            return (true, $"Ticket guardado en {rutaTxt}");
        }
        catch (Exception ex)
        {
            return (false, $"Error impresora ({modo}): {ex.Message}");
        }
    }
}
