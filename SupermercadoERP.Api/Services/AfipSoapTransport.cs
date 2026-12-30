using System.Text;

namespace SupermercadoERP.Api.Services;

/// <summary>
/// Abstracción del transporte SOAP hacia WSAA/WSFE de ARCA/AFIP.
/// Permite timeouts acotados en producción y pruebas determinísticas de demoras,
/// cortes de red y recuperación de CAE vía FECompConsultar.
/// </summary>
public interface IAfipSoapTransport
{
    Task<string> EnviarSoapAsync(string url, string soapAction, string soapXml, CancellationToken ct = default);
}

public sealed class HttpAfipSoapTransport : IAfipSoapTransport
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly TimeSpan _timeout;

    public HttpAfipSoapTransport(IHttpClientFactory httpFactory, IConfiguration? config = null)
    {
        _httpFactory = httpFactory;
        var secs = int.TryParse(config?["Afip:TimeoutSeconds"], out var s) && s is >= 3 and <= 120 ? s : 20;
        _timeout = TimeSpan.FromSeconds(secs);
    }

    public async Task<string> EnviarSoapAsync(string url, string soapAction, string soapXml, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);

        var client = _httpFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(soapXml, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", soapAction);

        try
        {
            using var resp = await client.SendAsync(req, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"ARCA/AFIP respondió HTTP {(int)resp.StatusCode}: {body}");
            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Tiempo de espera agotado ({_timeout.TotalSeconds:0}s) al comunicarse con ARCA/AFIP.");
        }
    }
}
