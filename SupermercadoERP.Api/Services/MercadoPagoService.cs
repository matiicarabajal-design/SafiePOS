using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace SupermercadoERP.Api.Services;

public record ConfigMercadoPagoDto(
    bool Habilitado,
    bool TieneAccessToken,
    string? UserId,
    string? ExternalPosId,
    string? ExternalStoreId
);

public record GuardarConfigMercadoPagoRequest(
    bool Habilitado,
    string? AccessToken,
    string? UserId,
    string? ExternalPosId,
    string? ExternalStoreId
);

public record OrdenQrMercadoPagoResultado(
    string ExternalReference,
    decimal Monto,
    string Estado,
    string Modo,
    string Mensaje
);

public class MercadoPagoService
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly IHttpClientFactory _httpFactory;
    private readonly SecretProtector _secrets;

    public MercadoPagoService(NpgsqlDataSource dataSource, IHttpClientFactory httpFactory, SecretProtector secrets)
    {
        _dataSource = dataSource;
        _httpFactory = httpFactory;
        _secrets = secrets;
    }

    public async Task<ConfigMercadoPagoDto> ObtenerConfigAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT habilitado, (access_token_cifrado IS NOT NULL AND access_token_cifrado <> ''),
                   user_id, external_pos_id, external_store_id
            FROM public.configuracion_mercadopago WHERE id = 1;
            """, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return new ConfigMercadoPagoDto(false, false, null, null, null);

        return new ConfigMercadoPagoDto(
            r.GetBoolean(0),
            r.GetBoolean(1),
            r.IsDBNull(2) ? null : r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4));
    }

    public async Task GuardarConfigAsync(GuardarConfigMercadoPagoRequest req)
    {
        var tokenCifrado = string.IsNullOrWhiteSpace(req.AccessToken)
            ? null
            : _secrets.Protect(req.AccessToken.Trim());

        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.configuracion_mercadopago (id, habilitado, access_token_cifrado, user_id, external_pos_id, external_store_id, actualizado_en)
            VALUES (1, @hab, @tok, @uid, @pos, @store, NOW())
            ON CONFLICT (id) DO UPDATE SET
                habilitado = EXCLUDED.habilitado,
                access_token_cifrado = CASE WHEN @tok IS NOT NULL AND @tok <> '' THEN @tok ELSE configuracion_mercadopago.access_token_cifrado END,
                user_id = EXCLUDED.user_id,
                external_pos_id = EXCLUDED.external_pos_id,
                external_store_id = EXCLUDED.external_store_id,
                actualizado_en = NOW();
            """, conn);

        cmd.Parameters.AddWithValue("hab", req.Habilitado);
        cmd.Parameters.AddWithValue("tok", (object?)tokenCifrado ?? DBNull.Value);
        cmd.Parameters.AddWithValue("uid", string.IsNullOrWhiteSpace(req.UserId) ? DBNull.Value : req.UserId.Trim());
        cmd.Parameters.AddWithValue("pos", string.IsNullOrWhiteSpace(req.ExternalPosId) ? DBNull.Value : req.ExternalPosId.Trim());
        cmd.Parameters.AddWithValue("store", string.IsNullOrWhiteSpace(req.ExternalStoreId) ? DBNull.Value : req.ExternalStoreId.Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<OrdenQrMercadoPagoResultado> CrearOrdenQrAsync(
        decimal monto, string? titulo, CancellationToken ct, string? externalPosIdOverride = null)
    {
        if (monto <= 0m)
            throw new InvalidOperationException("El monto para QR debe ser mayor a cero.");

        var (hab, token, userId, posIdGlobal) = await LeerCredencialesAsync();
        var posId = !string.IsNullOrWhiteSpace(externalPosIdOverride) ? externalPosIdOverride.Trim() : posIdGlobal;
        var externalRef = $"SAFIE-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        if (!hab || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(posId))
        {
            return new OrdenQrMercadoPagoResultado(
                externalRef, monto, "SIMULADO", "SIMULADO",
                "Mercado Pago no está habilitado/configurado aún. Configurá Access Token, UserId y ExternalPosId en Mantenimiento → Mercado Pago QR.");
        }

        var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var url = $"https://api.mercadopago.com/instore/qr/seller/collectors/{Uri.EscapeDataString(userId)}/pos/{Uri.EscapeDataString(posId)}/orders";
        var payload = new
        {
            external_reference = externalRef,
            title = string.IsNullOrWhiteSpace(titulo) ? "Compra SafiePOS" : titulo.Trim(),
            description = $"Venta POS ${monto:N2}",
            total_amount = Math.Round(monto, 2, MidpointRounding.AwayFromZero),
            items = new[]
            {
                new
                {
                    title = string.IsNullOrWhiteSpace(titulo) ? "Compra en Supermercado" : titulo.Trim(),
                    unit_price = Math.Round(monto, 2, MidpointRounding.AwayFromZero),
                    quantity = 1,
                    unit_measure = "unit",
                    total_amount = Math.Round(monto, 2, MidpointRounding.AwayFromZero)
                }
            }
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await client.PutAsync(url, content, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Mercado Pago rechazó la orden QR (HTTP {(int)resp.StatusCode}): {errBody}");
        }

        return new OrdenQrMercadoPagoResultado(
            externalRef, monto, "PENDIENTE", "PRODUCCION",
            $"Orden QR enviada al mostrador '{posId}' (Ref: {externalRef}). Esperando pago del cliente...");
    }

    public async Task<OrdenQrMercadoPagoResultado> ConsultarEstadoOrdenAsync(string externalReference, CancellationToken ct)
    {
        var (hab, token, _, _) = await LeerCredencialesAsync();
        if (!hab || string.IsNullOrWhiteSpace(token))
        {
            return new OrdenQrMercadoPagoResultado(externalReference, 0m, "SIMULADO", "SIMULADO",
                "Modo simulado: verificá manualmente el pago en tu app.");
        }

        var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var url = $"https://api.mercadopago.com/merchant_orders/search?external_reference={Uri.EscapeDataString(externalReference)}";

        using var resp = await client.GetAsync(url, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"No se pudo consultar estado en Mercado Pago (HTTP {(int)resp.StatusCode}).");

        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("elements", out var elems) && elems.GetArrayLength() > 0)
        {
            var order = elems[0];
            var status = order.TryGetProperty("order_status", out var st) ? (st.GetString() ?? "pending") : "pending";
            var paid = string.Equals(status, "paid", StringComparison.OrdinalIgnoreCase);
            var total = order.TryGetProperty("total_amount", out var ta) ? ta.GetDecimal() : 0m;
            return new OrdenQrMercadoPagoResultado(
                externalReference, total,
                paid ? "PAGADO" : status.ToUpperInvariant(),
                "PRODUCCION",
                paid ? $"¡Pago acreditado en Mercado Pago (${total:N2})!" : $"Estado actual en Mercado Pago: {status}");
        }

        return new OrdenQrMercadoPagoResultado(externalReference, 0m, "PENDIENTE", "PRODUCCION",
            "El cliente todavía no escaneó o completó el pago QR.");
    }

    private async Task<(bool Habilitado, string? Token, string? UserId, string? PosId)> LeerCredencialesAsync()
    {
        await using var conn = await _dataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT habilitado, access_token_cifrado, user_id, external_pos_id FROM public.configuracion_mercadopago WHERE id = 1;", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (false, null, null, null);

        var hab = r.GetBoolean(0);
        var tok = r.IsDBNull(1) ? null : _secrets.Unprotect(r.GetString(1));
        var uid = r.IsDBNull(2) ? null : r.GetString(2);
        var pos = r.IsDBNull(3) ? null : r.GetString(3);
        return (hab, tok, uid, pos);
    }
}
