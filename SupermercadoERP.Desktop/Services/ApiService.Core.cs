using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public partial class ApiService
{
    private bool _sesionExpiradaNotificada;

    /// <summary>Se dispara cuando una llamada autenticada recibe HTTP 401 Unauthorized.</summary>
    public event Action? SesionExpirada;

    /// <summary>Se dispara ante errores de red o HTTP 5xx inesperados.</summary>
    public event Action<string>? ErrorDeRedOApi;

    public void LimpiarSesion()
    {
        Token = null;
        UsuarioId = 0;
        Username = null;
        Rol = null;
        _http.DefaultRequestHeaders.Authorization = null;
        _sesionExpiradaNotificada = false;
    }

    private void VerificarRespuestaAuth(HttpResponseMessage response, Uri? requestUri = null)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(Token))
        {
            var path = requestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/auth/login", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/seguridad/autorizar-supervisor", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!_sesionExpiradaNotificada)
            {
                _sesionExpiradaNotificada = true;
                LimpiarSesion();
                SesionExpirada?.Invoke();
            }
        }
    }

    private sealed class SesionInterceptingHandler : DelegatingHandler
    {
        private readonly ApiService _owner;
        public SesionInterceptingHandler(ApiService owner) => _owner = owner;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            _owner.VerificarRespuestaAuth(response, request.RequestUri);
            return response;
        }
    }

    public static async Task<string> ExtraerMensajeErrorAsync(HttpResponseMessage response)
    {
        var raw = (await response.Content.ReadAsStringAsync()).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return $"Error HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";

        // Intentar leer RFC 7807 ProblemDetails o JSON { mensaje / error / detail / title }
        if (raw.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                foreach (var prop in new[] { "mensaje", "detail", "error", "message", "title" })
                {
                    if (root.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
                    {
                        var text = val.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                }
            }
            catch
            {
                // Si no es JSON válido, devolver texto crudo
            }
        }

        // Quitar comillas externas si vino como string JSON serializado
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            try
            {
                var unescaped = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrWhiteSpace(unescaped))
                    return unescaped;
            }
            catch { }
        }

        return raw;
    }

    private static readonly JsonSerializerOptions JsonReadOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static async Task<T?> DeserializarSeguroAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.StatusCode == HttpStatusCode.NoContent)
            return default;

        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
            return default;

        return JsonSerializer.Deserialize<T>(raw, JsonReadOpts);
    }

    protected async Task<List<T>> GetListAsync<T>(string url, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            VerificarRespuestaAuth(resp, resp.RequestMessage?.RequestUri);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode >= 500)
                    ErrorDeRedOApi?.Invoke(await ExtraerMensajeErrorAsync(resp));
                return new List<T>();
            }
            return await DeserializarSeguroAsync<List<T>>(resp, ct) ?? new List<T>();
        }
        catch (HttpRequestException ex)
        {
            ErrorDeRedOApi?.Invoke($"Error de conexión con el servidor: {ex.Message}");
            return new List<T>();
        }
        catch (TaskCanceledException)
        {
            ErrorDeRedOApi?.Invoke("Tiempo de espera agotado al consultar el servidor.");
            return new List<T>();
        }
        catch (JsonException ex)
        {
            ErrorDeRedOApi?.Invoke($"Respuesta inválida del servidor: {ex.Message}");
            return new List<T>();
        }
    }

    protected async Task<T?> GetOrDefaultAsync<T>(string url, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            VerificarRespuestaAuth(resp, resp.RequestMessage?.RequestUri);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode >= 500)
                    ErrorDeRedOApi?.Invoke(await ExtraerMensajeErrorAsync(resp));
                return default;
            }
            return await DeserializarSeguroAsync<T>(resp, ct);
        }
        catch (HttpRequestException ex)
        {
            ErrorDeRedOApi?.Invoke($"Error de conexión con el servidor: {ex.Message}");
            return default;
        }
        catch (TaskCanceledException)
        {
            ErrorDeRedOApi?.Invoke("Tiempo de espera agotado al consultar el servidor.");
            return default;
        }
        catch (JsonException ex)
        {
            ErrorDeRedOApi?.Invoke($"Respuesta inválida del servidor: {ex.Message}");
            return default;
        }
    }

    protected async Task<(bool Ok, string? Error)> PostAsync<TReq>(string url, TReq payload, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(url, payload, ct);
            VerificarRespuestaAuth(resp, resp.RequestMessage?.RequestUri);
            if (!resp.IsSuccessStatusCode)
                return (false, await ExtraerMensajeErrorAsync(resp));
            return (true, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, $"Sin conexión con el servidor: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return (false, "Tiempo de espera agotado al comunicarse con el servidor.");
        }
    }

    protected async Task<(bool Ok, TRes? Data, string? Error)> PostAsync<TReq, TRes>(string url, TReq payload, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(url, payload, ct);
            VerificarRespuestaAuth(resp, resp.RequestMessage?.RequestUri);
            if (!resp.IsSuccessStatusCode)
                return (false, default, await ExtraerMensajeErrorAsync(resp));
            var data = await DeserializarSeguroAsync<TRes>(resp, ct);
            return (true, data, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, default, $"Sin conexión con el servidor: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return (false, default, "Tiempo de espera agotado al comunicarse con el servidor.");
        }
        catch (JsonException ex)
        {
            return (false, default, $"Respuesta inválida del servidor: {ex.Message}");
        }
    }

    protected async Task<(bool Ok, string? Error)> PutAsync<TReq>(string url, TReq payload, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PutAsJsonAsync(url, payload, ct);
            VerificarRespuestaAuth(resp);
            if (!resp.IsSuccessStatusCode)
                return (false, await ExtraerMensajeErrorAsync(resp));
            return (true, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, $"Sin conexión con el servidor: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return (false, "Tiempo de espera agotado al comunicarse con el servidor.");
        }
    }

    protected async Task<(bool Ok, string? Error)> DeleteAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.DeleteAsync(url, ct);
            VerificarRespuestaAuth(resp);
            if (!resp.IsSuccessStatusCode)
                return (false, await ExtraerMensajeErrorAsync(resp));
            return (true, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, $"Sin conexión con el servidor: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return (false, "Tiempo de espera agotado al comunicarse con el servidor.");
        }
    }
}
