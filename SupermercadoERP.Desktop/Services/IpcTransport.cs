using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SupermercadoERP.Desktop.Services;

public static class IpcTransport
{
    public const string LocalUri = "ipc://local";
    public static readonly TimeSpan TimeoutPorDefecto = TimeSpan.FromSeconds(15);

    public static bool EsIpc(string? url) =>
        string.IsNullOrWhiteSpace(url)
        || url.Equals(LocalUri, StringComparison.OrdinalIgnoreCase)
        || url.Equals("local", StringComparison.OrdinalIgnoreCase);

    public static string NormalizarHuellaSha256(string? huella)
    {
        if (string.IsNullOrWhiteSpace(huella))
            return string.Empty;

        var sb = new StringBuilder(huella.Length);
        foreach (var ch in huella)
        {
            if (Uri.IsHexDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Valida el certificado TLS del servidor LAN: acepta si el SO ya confía en la cadena,
    /// o si coincide exactamente (en tiempo constante) con la huella SHA-256 fijada en terminal.json.
    /// Nunca acepta certificados arbitrarios.
    /// </summary>
    public static bool ValidarCertificadoServidor(
        X509Certificate? certificate,
        SslPolicyErrors sslPolicyErrors,
        string? expectedThumbprintSha256)
    {
        if (sslPolicyErrors == SslPolicyErrors.None)
            return true;

        var esperada = NormalizarHuellaSha256(expectedThumbprintSha256);
        if (esperada.Length != 64 || certificate is null)
            return false;

        var actual = NormalizarHuellaSha256(certificate.GetCertHashString(HashAlgorithmName.SHA256));
        if (actual.Length != esperada.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual),
            Encoding.ASCII.GetBytes(esperada));
    }

    public static string ObtenerRutaIpc()
    {
        if (OperatingSystem.IsWindows())
            return "supermercado-erp-local";

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return !string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir)
            ? Path.Combine(runtimeDir, "supermercado-erp.sock")
            : Path.Combine(Path.GetTempPath(), $"supermercado-erp-{Environment.UserName}.sock");
    }

    public static HttpClient CrearHttpClient(
        string? apiUrl,
        TimeSpan? timeout = null,
        DelegatingHandler? outerHandler = null,
        string? serverCertThumbprint = null)
    {
        var effectiveTimeout = timeout ?? TimeoutPorDefecto;

        if (!EsIpc(apiUrl))
        {
            var socketsHandler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            };

            if (!string.IsNullOrWhiteSpace(serverCertThumbprint))
            {
                var huella = NormalizarHuellaSha256(serverCertThumbprint);
                socketsHandler.SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                        ValidarCertificadoServidor(cert, errors, huella)
                };
            }

            HttpMessageHandler baseHandler = socketsHandler;
            if (outerHandler is not null)
            {
                outerHandler.InnerHandler = baseHandler;
                baseHandler = outerHandler;
            }
            var http = new HttpClient(baseHandler)
            {
                BaseAddress = new Uri(apiUrl!),
                Timeout = effectiveTimeout
            };
            return http;
        }

        var ipcPath = ObtenerRutaIpc();
        HttpMessageHandler handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                if (OperatingSystem.IsWindows())
                {
                    var pipe = new NamedPipeClientStream(
                        ".",
                        ipcPath,
                        PipeDirection.InOut,
                        PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(ct);
                    return pipe;
                }
                else
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(ipcPath), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
            }
        };

        if (outerHandler is not null)
        {
            outerHandler.InnerHandler = handler;
            handler = outerHandler;
        }

        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost"),
            Timeout = effectiveTimeout
        };

        return client;
    }
}
