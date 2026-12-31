using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace SupermercadoERP.Desktop.Services;

public partial class ApiService
{
    private readonly HttpClient _http;

    public string? Token { get; private set; }
    public long UsuarioId { get; private set; }
    public string? Username { get; private set; }
    public string? Rol { get; private set; }
    public string? UltimoErrorLogin { get; private set; }

    public ApiService(string baseUrl = IpcTransport.LocalUri, string? serverCertThumbprint = null)
    {
        var authHandler = new SesionInterceptingHandler(this);
        _http = IpcTransport.CrearHttpClient(baseUrl, outerHandler: authHandler, serverCertThumbprint: serverCertThumbprint);
    }

    public async Task<LoginResponse?> LoginAsync(string username, string password)
    {
        HttpResponseMessage response;
        UltimoErrorLogin = null;
        try
        {
            response = await _http.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        }
        catch (HttpRequestException ex)
        {
            UltimoErrorLogin = $"Sin conexión con la API IPC: {ex.Message}";
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            UltimoErrorLogin = response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? "Usuario o contraseña incorrectos."
                : await ExtraerMensajeErrorAsync(response);
            return null;
        }

        var data = await response.Content.ReadFromJsonAsync<LoginResponse>();
        if (data is not null)
        {
            Token = data.Token;
            UsuarioId = data.UsuarioId;
            Username = data.Username;
            Rol = data.Rol;
            _sesionExpiradaNotificada = false;
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", data.Token);
        }

        return data;
    }

    public Task<(bool Ok, string? Error)> CambiarMiPasswordAsync(string passwordActual, string nuevaPassword)
        => PostAsync("/api/v1/auth/cambiar-mi-password", new CambiarMiPasswordRequest(passwordActual, nuevaPassword));

    // --- Usuarios ---
    public Task<List<UsuarioResumenDto>> ObtenerUsuariosAsync()
        => GetListAsync<UsuarioResumenDto>("/api/v1/auth/usuarios");

    public async Task<(bool Ok, long? Id, string? Error)> CrearUsuarioAsync(CrearUsuarioRequest request)
    {
        var (ok, data, error) = await PostAsync<CrearUsuarioRequest, CrearUsuarioResponse>("/api/v1/auth/usuarios", request);
        return (ok, data?.Id, error);
    }

    public Task<(bool Ok, string? Error)> ActualizarUsuarioAsync(long id, ActualizarUsuarioRequest request)
        => PutAsync($"/api/v1/auth/usuarios/{id}", request);

    public Task<(bool Ok, string? Error)> CambiarPasswordUsuarioAsync(long id, string nuevaPassword)
        => PutAsync($"/api/v1/auth/usuarios/{id}/password", nuevaPassword);

    // --- Categorías ---
    public Task<List<CategoriaDto>> ObtenerCategoriasAsync()
        => GetListAsync<CategoriaDto>("/api/v1/categorias");

    public async Task<(bool Ok, long? Id, string? Error)> CrearCategoriaAsync(CrearCategoriaRequest request)
    {
        var (ok, data, error) = await PostAsync<CrearCategoriaRequest, CrearCategoriaResponse>("/api/v1/categorias", request);
        return (ok, data?.Id, error);
    }

    public async Task<(bool Ok, string? Error)> ActualizarCategoriaAsync(long id, ActualizarCategoriaRequest request)
    {
        var response = await _http.PutAsJsonAsync($"/api/v1/categorias/{id}", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> EliminarCategoriaAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/categorias/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    // --- Productos ---
    public async Task<List<ProductoDto>> ObtenerProductosAsync()
    {
        var response = await _http.GetAsync("/api/v1/productos");
        if (!response.IsSuccessStatusCode)
            return new List<ProductoDto>();

        return await response.Content.ReadFromJsonAsync<List<ProductoDto>>() ?? new List<ProductoDto>();
    }

    public async Task<ResultadoPaginadoDto<ProductoDto>?> BuscarProductosPaginadoAsync(
        string? q = null, long? categoriaId = null, bool soloActivos = true, int page = 1, int pageSize = 50)
    {
        var qs = new List<string>
        {
            $"soloActivos={(soloActivos ? "true" : "false")}",
            $"page={Math.Max(1, page)}",
            $"pageSize={Math.Clamp(pageSize, 1, 200)}"
        };
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q.Trim())}");
        if (categoriaId.HasValue && categoriaId.Value > 0) qs.Add($"categoriaId={categoriaId.Value}");

        var response = await _http.GetAsync($"/api/v1/productos/buscar?{string.Join("&", qs)}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ResultadoPaginadoDto<ProductoDto>>();
    }

    public async Task<ProductoDto?> BuscarProductoPorCodigoAsync(string codigoBarras)
    {
        var response = await _http.GetAsync($"/api/v1/productos/codigo/{Uri.EscapeDataString(codigoBarras)}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ProductoDto>();
    }

    public async Task<(bool Ok, long? Id, string? Error)> CrearProductoAsync(CrearProductoRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/productos", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CrearProductoResponse>();
        return (true, data?.Id, null);
    }

    public async Task<(bool Ok, string? Error)> ActualizarProductoAsync(long id, ActualizarProductoRequest request)
    {
        var response = await _http.PutAsJsonAsync($"/api/v1/productos/{id}", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> EliminarProductoAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/productos/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<(bool Ok, List<PreviewAjusteProductoDto>? Data, string? Error)> PreviewAjustePreciosAsync(AjustePreciosRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/productos/ajustar-precios/preview", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<List<PreviewAjusteProductoDto>>() ?? new List<PreviewAjusteProductoDto>();
        return (true, data, null);
    }

    public async Task<(bool Ok, AjustePreciosResultadoDto? Data, string? Error)> AplicarAjustePreciosAsync(AjustePreciosRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/productos/ajustar-precios", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<AjustePreciosResultadoDto>();
        return (true, data, null);
    }

    public async Task<(bool Ok, AjustePreciosResultadoDto? Data, string? Error)> RevertirAjustePreciosAsync(long historialId)
    {
        var response = await _http.PostAsync($"/api/v1/productos/ajustar-precios/{historialId}/revertir", null);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<AjustePreciosResultadoDto>();
        return (true, data, null);
    }

    public async Task<List<HistorialAjustePreciosDto>> ObtenerHistorialAjustesPreciosAsync(int limite = 30)
    {
        var response = await _http.GetAsync($"/api/v1/productos/ajustar-precios/historial?limite={limite}");
        if (!response.IsSuccessStatusCode)
            return new List<HistorialAjustePreciosDto>();

        return await response.Content.ReadFromJsonAsync<List<HistorialAjustePreciosDto>>() ?? new List<HistorialAjustePreciosDto>();
    }

    // --- Stock ---
    public async Task<StockDto?> ObtenerStockAsync(long sucursalId, long productoId)
    {
        var response = await _http.GetAsync($"/api/v1/stock/{sucursalId}/{productoId}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<StockDto>();
    }

    public async Task<List<MovimientoStockDto>> ObtenerMovimientosStockAsync(long productoId)
    {
        var response = await _http.GetAsync($"/api/v1/stock/movimientos/producto/{productoId}");
        if (!response.IsSuccessStatusCode)
            return new List<MovimientoStockDto>();

        return await response.Content.ReadFromJsonAsync<List<MovimientoStockDto>>() ?? new List<MovimientoStockDto>();
    }

    public async Task<(bool Ok, long? Id, string? Error)> RegistrarMovimientoStockAsync(RegistrarMovimientoStockRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/stock/movimientos", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<RegistrarMovimientoStockResponse>();
        return (true, data?.Id, null);
    }

    // --- Ventas ---
    public Task<(bool Ok, RegistrarVentaResponse? Data, string? Error)> RegistrarVentaAsync(RegistrarVentaRequest request)
        => PostAsync<RegistrarVentaRequest, RegistrarVentaResponse>("/api/v1/ventas", request);

    public Task<(bool Ok, RegistrarVentaResponse? Data, string? Error, bool EsErrorRed)> RegistrarVentaConEstadoRedAsync(RegistrarVentaRequest request)
        => PostConEstadoRedAsync<RegistrarVentaRequest, RegistrarVentaResponse>("/api/v1/ventas", request);

    public Task<List<VentaResumenDto>> ObtenerVentasRecientesAsync(int limite = 50)
        => GetListAsync<VentaResumenDto>($"/api/v1/ventas?limite={limite}");

    public async Task<ResultadoPaginadoDto<VentaResumenDto>?> BuscarVentasAsync(
        string? q = null, string? desde = null, string? hasta = null, string? estado = null,
        short? medioPagoId = null, long? clienteId = null, int page = 1, int pageSize = 40)
    {
        var qs = new List<string>
        {
            $"page={Math.Max(1, page)}",
            $"pageSize={Math.Clamp(pageSize, 1, 200)}"
        };
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q.Trim())}");
        if (!string.IsNullOrWhiteSpace(desde)) qs.Add($"desde={Uri.EscapeDataString(desde.Trim())}");
        if (!string.IsNullOrWhiteSpace(hasta)) qs.Add($"hasta={Uri.EscapeDataString(hasta.Trim())}");
        if (!string.IsNullOrWhiteSpace(estado) && !estado.Equals("TODOS", StringComparison.OrdinalIgnoreCase))
            qs.Add($"estado={Uri.EscapeDataString(estado.Trim())}");
        if (medioPagoId.HasValue && medioPagoId.Value > 0) qs.Add($"medioPagoId={medioPagoId.Value}");
        if (clienteId.HasValue && clienteId.Value > 0) qs.Add($"clienteId={clienteId.Value}");

        var response = await _http.GetAsync($"/api/v1/ventas/buscar?{string.Join("&", qs)}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ResultadoPaginadoDto<VentaResumenDto>>();
    }

    public async Task<VentaDetalleDto?> ObtenerVentaPorIdAsync(long id)
    {
        var response = await _http.GetAsync($"/api/v1/ventas/{id}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<VentaDetalleDto>();
    }

    public async Task<(bool Conectado, RegistrarVentaResponse? Venta, string? Error)> ObtenerVentaPorIdempotencyKeyAsync(Guid idempotencyKey)
    {
        try
        {
            var response = await _http.GetAsync($"/api/v1/ventas/por-idempotency-key/{idempotencyKey}");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return (true, null, null);

            if (!response.IsSuccessStatusCode)
                return (false, null, await ExtraerMensajeErrorAsync(response));

            var data = await response.Content.ReadFromJsonAsync<RegistrarVentaResponse>();
            return (true, data, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public async Task<(bool Ok, AnularVentaResponse? Data, string? Error)> AnularVentaAsync(
        long id, string? motivo = null, long? cajaId = null, string? resolucionFiadoPagado = null, bool confirmarImpactoCajaAjena = false)
    {
        var response = await _http.PostAsJsonAsync(
            $"/api/v1/ventas/{id}/anular",
            new AnularVentaRequest(motivo, cajaId, resolucionFiadoPagado, confirmarImpactoCajaAjena));
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return (true, new AnularVentaResponse(true), null);

        try
        {
            var data = await response.Content.ReadFromJsonAsync<AnularVentaResponse>();
            return (true, data ?? new AnularVentaResponse(true), null);
        }
        catch
        {
            return (true, new AnularVentaResponse(true), null);
        }
    }

    public async Task<List<ContracargoPendienteDto>> ObtenerContracargosAsync(string? estado = null, long? ventaId = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (ventaId.HasValue) qs.Add($"ventaId={ventaId.Value}");
        var url = qs.Count == 0 ? "/api/v1/ventas/contracargos" : $"/api/v1/ventas/contracargos?{string.Join("&", qs)}";

        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
            return new List<ContracargoPendienteDto>();

        return await response.Content.ReadFromJsonAsync<List<ContracargoPendienteDto>>() ?? new List<ContracargoPendienteDto>();
    }

    public async Task<(bool Ok, string Mensaje)> ResolverContracargoAsync(long contracargoId, string referenciaReversa, string? observaciones = null)
    {
        var response = await _http.PostAsJsonAsync(
            $"/api/v1/ventas/contracargos/{contracargoId}/resolver",
            new ResolverContracargoRequest(referenciaReversa, observaciones));
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, string.IsNullOrWhiteSpace(err) ? (response.ReasonPhrase ?? "Error al resolver contracargo.") : err);
        }

        return (true, $"Contracargo #{contracargoId} marcado como resuelto.");
    }

    public async Task<List<DevolucionResumenDto>> ObtenerDevolucionesVentaAsync(long ventaId)
    {
        var response = await _http.GetAsync($"/api/v1/ventas/{ventaId}/devoluciones");
        if (!response.IsSuccessStatusCode)
            return new List<DevolucionResumenDto>();

        return await response.Content.ReadFromJsonAsync<List<DevolucionResumenDto>>() ?? new List<DevolucionResumenDto>();
    }

    public async Task<(bool Ok, RegistrarDevolucionResponse? Data, string? Error)> RegistrarDevolucionAsync(long ventaId, RegistrarDevolucionRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/ventas/{ventaId}/devoluciones", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<RegistrarDevolucionResponse>();
        return (true, data, null);
    }

    // --- Cajas ---
    public async Task<CajaDto?> ObtenerCajaAbiertaAsync(long sucursalId = 1, short numeroCaja = 1)
    {
        var response = await _http.GetAsync($"/api/v1/cajas/abierta/{sucursalId}/{numeroCaja}");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<CajaDto>();
    }

    public async Task<(bool Ok, long? CajaId, string? Error)> AbrirCajaAsync(AbrirCajaRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/cajas/abrir", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<AbrirCajaResponse>();
        return (true, data?.Id, null);
    }

    public async Task<(bool Ok, CajaDto? Data, string? Error)> CerrarCajaAsync(long cajaId, CerrarCajaRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/cajas/{cajaId}/cerrar", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CajaDto>();
        return (true, data, null);
    }

    public async Task<List<CajaResumenDto>> ObtenerHistorialCajasAsync(int limite = 30)
    {
        var response = await _http.GetAsync($"/api/v1/cajas/historial?limite={limite}");
        if (!response.IsSuccessStatusCode)
            return new List<CajaResumenDto>();

        return await response.Content.ReadFromJsonAsync<List<CajaResumenDto>>() ?? new List<CajaResumenDto>();
    }

    public async Task<ArqueoCajaDto?> ObtenerArqueoCajaAsync(long cajaId)
    {
        var response = await _http.GetAsync($"/api/v1/cajas/{cajaId}/arqueo");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ArqueoCajaDto>();
    }

    public async Task<List<MovimientoCajaDto>> ObtenerMovimientosCajaAsync(long cajaId)
    {
        var response = await _http.GetAsync($"/api/v1/cajas/{cajaId}/movimientos");
        if (!response.IsSuccessStatusCode)
            return new List<MovimientoCajaDto>();

        return await response.Content.ReadFromJsonAsync<List<MovimientoCajaDto>>() ?? new List<MovimientoCajaDto>();
    }

    public async Task<(bool Ok, long? Id, string? Error)> RegistrarMovimientoCajaAsync(long cajaId, CrearMovimientoCajaRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/cajas/{cajaId}/movimientos", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CrearMovimientoCajaResponse>();
        return (true, data?.Id, null);
    }

    // --- Reportes ---
    public async Task<ResumenVentasDiarioDto?> ObtenerResumenDiarioAsync(string? fecha = null)
    {
        var url = string.IsNullOrWhiteSpace(fecha)
            ? "/api/v1/reportes/ventas-diarias"
            : $"/api/v1/reportes/ventas-diarias?fecha={Uri.EscapeDataString(fecha.Trim())}";

        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ResumenVentasDiarioDto>();
    }

    public async Task<List<StockBajoDto>> ObtenerStockBajoAsync(long sucursalId = 1, bool incluirSinMinimo = false)
    {
        var qs = $"sucursalId={sucursalId}&incluirSinMinimo={(incluirSinMinimo ? "true" : "false")}";
        var response = await _http.GetAsync($"/api/v1/reportes/stock-bajo?{qs}");
        if (!response.IsSuccessStatusCode)
            return new List<StockBajoDto>();

        return await response.Content.ReadFromJsonAsync<List<StockBajoDto>>() ?? new List<StockBajoDto>();
    }

    public async Task<(bool Ok, string? Error)> ActualizarStockMinimoAsync(long productoId, decimal stockMinimo)
    {
        var response = await _http.PutAsJsonAsync(
            $"/api/v1/productos/{productoId}/stock-minimo",
            new ActualizarStockMinimoRequest(stockMinimo));
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    // --- Proveedores ---
    public async Task<List<ProveedorDto>> ObtenerProveedoresAsync()
    {
        var response = await _http.GetAsync("/api/v1/proveedores");
        if (!response.IsSuccessStatusCode)
            return new List<ProveedorDto>();

        return await response.Content.ReadFromJsonAsync<List<ProveedorDto>>() ?? new List<ProveedorDto>();
    }

    public async Task<(bool Ok, long? Id, string? Error)> CrearProveedorAsync(CrearProveedorRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/proveedores", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CrearProveedorResponse>();
        return (true, data?.Id, null);
    }

    public async Task<(bool Ok, string? Error)> ActualizarProveedorAsync(long id, ActualizarProveedorRequest request)
    {
        var response = await _http.PutAsJsonAsync($"/api/v1/proveedores/{id}", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> EliminarProveedorAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/proveedores/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    // --- Compras ---
    public async Task<List<CompraResumenDto>> ObtenerComprasRecientesAsync(int limite = 50)
    {
        var response = await _http.GetAsync($"/api/v1/compras?limite={limite}");
        if (!response.IsSuccessStatusCode)
            return new List<CompraResumenDto>();

        return await response.Content.ReadFromJsonAsync<List<CompraResumenDto>>() ?? new List<CompraResumenDto>();
    }

    public async Task<(bool Ok, RegistrarCompraResponse? Data, string? Error)> RegistrarCompraAsync(RegistrarCompraRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/compras", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<RegistrarCompraResponse>();
        return (true, data, null);
    }

    public async Task<bool> RequiereSetupAsync()
    {
        try
        {
            var resp = await _http.GetAsync("api/v1/auth/requiere-setup");
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("requiereSetup", out var prop) && prop.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    public async Task<(bool Ok, string Mensaje)> SetupInicialAsync(string username, string password)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("api/v1/auth/setup-inicial", new { Username = username, Password = password });
            if (resp.IsSuccessStatusCode)
                return (true, "Administrador creado correctamente.");

            var body = await resp.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(body) ? $"Error HTTP {(int)resp.StatusCode}" : body);
        }
        catch (Exception ex)
        {
            return (false, $"No se pudo conectar con la API: {ex.Message}");
        }
    }

    // --- Clientes y Cuenta Corriente ---
    public async Task<List<ClienteDto>> ObtenerClientesAsync(bool incluirInactivos = false, string? buscar = null)
    {
        var qs = new List<string>();
        if (incluirInactivos) qs.Add("incluirInactivos=true");
        if (!string.IsNullOrWhiteSpace(buscar)) qs.Add($"buscar={Uri.EscapeDataString(buscar.Trim())}");
        var url = "/api/v1/clientes" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");

        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
            return new List<ClienteDto>();

        return await response.Content.ReadFromJsonAsync<List<ClienteDto>>() ?? new List<ClienteDto>();
    }

    public async Task<ResumenCuentaCorrienteDto?> ObtenerResumenClientesAsync()
    {
        var response = await _http.GetAsync("/api/v1/clientes/resumen");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ResumenCuentaCorrienteDto>();
    }

    public async Task<(bool Ok, long? Id, string? Error)> CrearClienteAsync(CrearClienteRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/clientes", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CrearClienteResponse>();
        return (true, data?.Id, null);
    }

    public async Task<(bool Ok, string? Error)> ActualizarClienteAsync(long id, ActualizarClienteRequest request)
    {
        var response = await _http.PutAsJsonAsync($"/api/v1/clientes/{id}", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> EliminarClienteAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/clientes/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        return (true, null);
    }

    public async Task<List<MovimientoCuentaCorrienteDto>> ObtenerMovimientosClienteAsync(long clienteId, int limite = 100)
    {
        var response = await _http.GetAsync($"/api/v1/clientes/{clienteId}/movimientos?limite={limite}");
        if (!response.IsSuccessStatusCode)
            return new List<MovimientoCuentaCorrienteDto>();

        return await response.Content.ReadFromJsonAsync<List<MovimientoCuentaCorrienteDto>>() ?? new List<MovimientoCuentaCorrienteDto>();
    }

    public async Task<List<ComprobantePendienteClienteDto>> ObtenerComprobantesPendientesClienteAsync(long clienteId)
    {
        var response = await _http.GetAsync($"/api/v1/clientes/{clienteId}/comprobantes-pendientes");
        if (!response.IsSuccessStatusCode)
            return new List<ComprobantePendienteClienteDto>();

        return await response.Content.ReadFromJsonAsync<List<ComprobantePendienteClienteDto>>()
               ?? new List<ComprobantePendienteClienteDto>();
    }

    public async Task<(bool Ok, MovimientoClienteResultadoDto? Data, string? Error)> RegistrarPagoClienteAsync(long clienteId, RegistrarPagoClienteRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/clientes/{clienteId}/pagos", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<MovimientoClienteResultadoDto>();
        return (true, data, null);
    }

    public async Task<(bool Ok, MovimientoClienteResultadoDto? Data, string? Error)> AjustarSaldoClienteAsync(long clienteId, AjustarSaldoClienteRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/clientes/{clienteId}/ajustar-saldo", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<MovimientoClienteResultadoDto>();
        return (true, data, null);
    }

    // --- Importación / Exportación CSV ---
    public async Task<(bool Ok, byte[]? Bytes, string? FileName, string? Error)> ExportarProductosCsvAsync(long sucursalId = 1)
    {
        var response = await _http.GetAsync($"/api/v1/productos/exportar-csv?sucursalId={sucursalId}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync();
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                       ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        return (true, bytes, fileName, null);
    }

    public async Task<(bool Ok, ImportarProductosResultadoDto? Data, string? Error)> PreviewImportarProductosCsvAsync(ImportarProductosCsvRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/productos/importar-csv/preview", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<ImportarProductosResultadoDto>();
        return (true, data, null);
    }

    public async Task<(bool Ok, ImportarProductosResultadoDto? Data, string? Error)> ImportarProductosCsvAsync(ImportarProductosCsvRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/productos/importar-csv", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var data = await response.Content.ReadFromJsonAsync<ImportarProductosResultadoDto>();
        return (true, data, null);
    }

    public async Task<(bool Ok, byte[]? Bytes, string? FileName, string? Error)> ExportarCierresCajaCsvAsync(string? desde = null, string? hasta = null, int limite = 500)
    {
        var qs = new List<string> { $"limite={limite}" };
        if (!string.IsNullOrWhiteSpace(desde)) qs.Add($"desde={Uri.EscapeDataString(desde.Trim())}");
        if (!string.IsNullOrWhiteSpace(hasta)) qs.Add($"hasta={Uri.EscapeDataString(hasta.Trim())}");
        var url = "/api/v1/cajas/exportar-csv?" + string.Join("&", qs);

        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync();
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                       ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        return (true, bytes, fileName, null);
    }

    // --- Promociones ---
    public async Task<List<PromocionDto>> ObtenerPromocionesAsync()
    {
        var response = await _http.GetAsync("/api/v1/promociones");
        if (!response.IsSuccessStatusCode)
            return new List<PromocionDto>();

        return await response.Content.ReadFromJsonAsync<List<PromocionDto>>() ?? new List<PromocionDto>();
    }

    public async Task<(bool Ok, string? Error)> CrearPromocionAsync(CrearPromocionRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/promociones", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DesactivarPromocionAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/promociones/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    // --- Lotes / Vencimientos ---
    public async Task<List<LotePorVencerDto>> ObtenerLotesPorVencerAsync(int dias = 30)
    {
        var response = await _http.GetAsync($"/api/v1/lotes/por-vencer?dias={dias}");
        if (!response.IsSuccessStatusCode)
            return new List<LotePorVencerDto>();

        return await response.Content.ReadFromJsonAsync<List<LotePorVencerDto>>() ?? new List<LotePorVencerDto>();
    }

    public async Task<(bool Ok, string? Error)> CrearLoteAsync(CrearLoteRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/lotes", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DesactivarLoteAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/lotes/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    // --- Listas de precios ---
    public async Task<List<ListaPrecioDto>> ObtenerListasPreciosAsync()
    {
        var response = await _http.GetAsync("/api/v1/promociones/listas");
        if (!response.IsSuccessStatusCode)
            return new List<ListaPrecioDto>();

        return await response.Content.ReadFromJsonAsync<List<ListaPrecioDto>>() ?? new List<ListaPrecioDto>();
    }

    public async Task<(bool Ok, string? Error)> CrearListaPrecioAsync(CrearListaPrecioRequest request)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/promociones/listas", request);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DesactivarListaPrecioAsync(long id)
    {
        var response = await _http.DeleteAsync($"/api/v1/promociones/listas/{id}");
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }
        return (true, null);
    }

    // --- Conciliación de medios de pago ---
    // --- Rentabilidad y Libros IVA ---
    public async Task<RentabilidadReporteDto?> ObtenerRentabilidadAsync(DateOnly desde, DateOnly hasta)
    {
        var url = $"/api/v1/reportes/rentabilidad?desde={desde:yyyy-MM-dd}&hasta={hasta:yyyy-MM-dd}";
        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<RentabilidadReporteDto>();
    }

    public async Task<(bool Ok, byte[]? Bytes, string? Error)> DescargarLibroIvaCsvAsync(string tipo, DateOnly desde, DateOnly hasta)
    {
        var endpoint = tipo == "compras" ? "libro-iva-compras" : "libro-iva-ventas";
        var url = $"/api/v1/reportes/{endpoint}?desde={desde:yyyy-MM-dd}&hasta={hasta:yyyy-MM-dd}";
        var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, null, string.IsNullOrWhiteSpace(err) ? response.ReasonPhrase : err);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync();
        return (true, bytes, null);
    }

    // --- Mantenimiento, Backups y Diagnóstico ---
    public async Task<BackupsListaResponse?> ObtenerBackupsAsync()
    {
        var response = await _http.GetAsync("/api/v1/mantenimiento/backups");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<BackupsListaResponse>();
    }

    public async Task<(bool Ok, string Mensaje)> CrearBackupAsync()
    {
        var response = await _http.PostAsync("/api/v1/mantenimiento/backup", null);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? (response.ReasonPhrase ?? "Error al generar backup.") : err);
        }

        var data = await response.Content.ReadFromJsonAsync<CrearBackupResponse>();
        return (true, data?.Mensaje ?? "Backup generado correctamente.");
    }

    public async Task<(bool Valido, string Detalle)> VerificarBackupAsync(string nombre)
    {
        var response = await _http.PostAsync($"/api/v1/mantenimiento/backups/{Uri.EscapeDataString(nombre)}/verificar", null);
        if (!response.IsSuccessStatusCode)
            return (false, "No se pudo verificar el archivo de backup.");

        var data = await response.Content.ReadFromJsonAsync<VerificarBackupResponse>();
        return (data?.Valido ?? false, data?.Detalle ?? "Sin detalle.");
    }

    public async Task<DiagnosticoSistemaDto?> ObtenerDiagnosticoAsync()
    {
        var response = await _http.GetAsync("/api/v1/mantenimiento/diagnostico");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<DiagnosticoSistemaDto>();
    }

    public async Task<ChecklistProduccionResumenDto?> ObtenerChecklistProduccionAsync()
    {
        var response = await _http.GetAsync("/api/v1/mantenimiento/checklist-produccion");
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ChecklistProduccionResumenDto>();
    }

    // --- Contingencia ARCA ---
    public async Task<List<ContingenciaFiscalItemDto>> ObtenerContingenciaFiscalAsync(int limite = 50)
    {
        var response = await _http.GetAsync($"/api/v1/fiscal/contingencia?limite={limite}");
        if (!response.IsSuccessStatusCode)
            return new List<ContingenciaFiscalItemDto>();

        return await response.Content.ReadFromJsonAsync<List<ContingenciaFiscalItemDto>>() ?? new List<ContingenciaFiscalItemDto>();
    }

    public async Task<(bool Ok, string Mensaje)> ReintentarContingenciaFiscalAsync()
    {
        var response = await _http.PostAsync("/api/v1/fiscal/contingencia/reintentar", null);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync();
            return (false, string.IsNullOrWhiteSpace(err) ? (response.ReasonPhrase ?? "Error al reintentar.") : err);
        }

        var data = await response.Content.ReadFromJsonAsync<ReintentarContingenciaResponse>();
        return (true, data?.Mensaje ?? "Reintento ejecutado.");
    }

    // --- Seguridad y PIN de Supervisor ---
    public async Task<(bool Ok, string Mensaje)> ConfigurarPinSupervisorAsync(string pin)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/seguridad/pin-supervisor", new { pin });
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, string.IsNullOrWhiteSpace(err) ? "No se pudo guardar el PIN." : err);
        }
        var okMsg = await ExtraerMensajeErrorAsync(response);
        return (true, string.IsNullOrWhiteSpace(okMsg) ? "PIN personal de supervisor configurado correctamente." : okMsg);
    }

    public async Task<(bool Ok, string Mensaje)> ConfigurarPinSupervisorParaUsuarioAsync(long usuarioId, string pin)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/seguridad/pin-supervisor/{usuarioId}", new { pin });
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, string.IsNullOrWhiteSpace(err) ? "No se pudo guardar el PIN del usuario." : err);
        }
        var okMsg = await ExtraerMensajeErrorAsync(response);
        return (true, string.IsNullOrWhiteSpace(okMsg) ? "PIN de supervisor asignado correctamente." : okMsg);
    }

    public void LimpiarSupervisorToken()
    {
        _http.DefaultRequestHeaders.Remove("X-Supervisor-Token");
    }

    public async Task<(bool Autorizado, string Mensaje)> AutorizarSupervisorAsync(
        string pin,
        string motivo,
        string? terminalNombre = null,
        short? numeroCaja = null,
        long? cajaId = null)
    {
        LimpiarSupervisorToken();
        var response = await _http.PostAsJsonAsync("/api/v1/seguridad/autorizar-supervisor", new
        {
            pin,
            motivo,
            terminalNombre,
            numeroCaja,
            cajaId
        });
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            return (false, "Demasiados intentos fallidos. Esperá 1 minuto antes de volver a intentar.");
        }
        if (!response.IsSuccessStatusCode)
        {
            var err = await ExtraerMensajeErrorAsync(response);
            return (false, string.IsNullOrWhiteSpace(err) ? "PIN de supervisor inválido." : err);
        }

        string supervisorNombre = "supervisor";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var tokProp))
            {
                var token = tokProp.GetString();
                if (!string.IsNullOrWhiteSpace(token))
                    _http.DefaultRequestHeaders.Add("X-Supervisor-Token", token);
            }
            if (doc.RootElement.TryGetProperty("supervisor", out var supProp) && supProp.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var sup = supProp.GetString();
                if (!string.IsNullOrWhiteSpace(sup))
                    supervisorNombre = sup;
            }
        }
        catch { }

        return (true, $"Autorizado por {supervisorNombre}.");
    }

    // --- Recepción Rápida de Mercadería ---
    public Task<ProductoRecepcionDto?> BuscarProductoRecepcionAsync(string codigo, long sucursalId = 1)
        => GetOrDefaultAsync<ProductoRecepcionDto>($"/api/v1/recepcion/buscar?codigo={Uri.EscapeDataString(codigo)}&sucursalId={sucursalId}");

    public async Task<string?> GenerarCodigoInternoAsync()
    {
        var data = await GetOrDefaultAsync<GenerarCodigoResponse>("/api/v1/recepcion/generar-codigo");
        return data?.CodigoBarras;
    }

    public async Task<(bool Ok, string Mensaje)> RegistrarRecepcionRapidaAsync(RecepcionRapidaRequest request)
    {
        var (ok, data, error) = await PostAsync<RecepcionRapidaRequest, RecepcionRapidaResponse>("/api/v1/recepcion/registrar", request);
        return ok
            ? (true, data?.Mensaje ?? "Recepción registrada correctamente.")
            : (false, error ?? "Error al registrar recepción.");
    }

    // --- Alertas configurables de vencimiento ---
    public async Task<int> ObtenerDiasAlertaVencimientoAsync()
    {
        var data = await GetOrDefaultAsync<AlertaVencimientoConfigDto>("/api/v1/lotes/alerta-config");
        return data?.DiasAlerta ?? 30;
    }

    public async Task<(bool Ok, string Mensaje)> GuardarDiasAlertaVencimientoAsync(int diasAlerta)
    {
        var (ok, error) = await PutAsync("/api/v1/lotes/alerta-config", new { diasAlerta });
        return ok
            ? (true, $"Alerta configurada en {diasAlerta} días.")
            : (false, error ?? "No se pudo guardar la alerta.");
    }

    // --- Dashboard Admin ---
    public Task<DashboardResumenDto?> ObtenerDashboardResumenAsync(long sucursalId = 1)
        => GetOrDefaultAsync<DashboardResumenDto>($"/api/v1/dashboard/resumen?sucursalId={sucursalId}");

    public async Task RegistrarAuditoriaSilenciosaAsync(
        string accion,
        string entidad,
        string? entidadId = null,
        string? detalle = null,
        string? terminalNombre = null)
    {
        try
        {
            await _http.PostAsJsonAsync("api/v1/auditoria", new
            {
                accion,
                entidad,
                entidadId,
                detalle,
                terminalNombre
            });
        }
        catch
        {
            // Auditoría silenciosa: nunca debe bloquear la operación del POS
        }
    }

    public async Task<(bool Ok, string Mensaje)> RestaurarBackupAsync(string nombre)
    {
        try
        {
            var resp = await _http.PostAsync($"/api/v1/mantenimiento/backups/{Uri.EscapeDataString(nombre)}/restaurar", null);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("error", out var err))
                        return (false, err.GetString() ?? body);
                }
                catch { }
                return (false, string.IsNullOrWhiteSpace(body) ? $"Error HTTP {(int)resp.StatusCode}" : body);
            }
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("mensaje", out var msg))
                    return (true, msg.GetString() ?? "Backup restaurado.");
            }
            catch { }
            return (true, "Backup restaurado correctamente.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<ResumenAuditoriaHoyDto?> ObtenerResumenAuditoriaHoyAsync()
    {
        try
        {
            var resp = await _http.GetAsync("/api/v1/auditoria/resumen-hoy");
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<ResumenAuditoriaHoyDto>();
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<AuditoriaEventoDto>> ListarAuditoriaAsync(int limite = 150, string? accion = null, string? buscar = null)
    {
        try
        {
            var qs = new System.Collections.Generic.List<string> { $"limite={Math.Clamp(limite, 1, 500)}" };
            if (!string.IsNullOrWhiteSpace(accion))
                qs.Add($"accion={Uri.EscapeDataString(accion.Trim())}");
            if (!string.IsNullOrWhiteSpace(buscar))
                qs.Add($"buscar={Uri.EscapeDataString(buscar.Trim())}");

            var resp = await _http.GetAsync($"/api/v1/auditoria?{string.Join("&", qs)}");
            if (!resp.IsSuccessStatusCode) return new List<AuditoriaEventoDto>();
            return await resp.Content.ReadFromJsonAsync<List<AuditoriaEventoDto>>() ?? new List<AuditoriaEventoDto>();
        }
        catch
        {
            return new List<AuditoriaEventoDto>();
        }
    }
}

public record ResumenAuditoriaHoyDto(
    long ItemsQuitados,
    long AperturasCajon,
    long AutorizacionesPin,
    long PinsFallidos,
    long Anulaciones = 0,
    long Devoluciones = 0,
    long DiferenciasArqueo = 0,
    long EgresosCaja = 0,
    long DescuentosAltos = 0,
    long BajasPrecio = 0,
    long AjustesStockNegativo = 0,
    long AjustesCreditoCliente = 0,
    long CarritosVaciados = 0,
    long LoginsFallidos = 0,
    long VentasStockNegativo = 0
)
{
    public long TotalEventosAntifraude =>
        ItemsQuitados + AperturasCajon + AutorizacionesPin + PinsFallidos +
        Anulaciones + Devoluciones + DiferenciasArqueo + EgresosCaja +
        DescuentosAltos + BajasPrecio + AjustesStockNegativo +
        AjustesCreditoCliente + CarritosVaciados + LoginsFallidos + VentasStockNegativo;
}

public record AuditoriaEventoDto(
    long Id,
    string Usuario,
    string Terminal,
    string Accion,
    string Entidad,
    string EntidadId,
    string Detalle,
    string Ip,
    DateTime CreadoEn
)
{
    public string FechaTexto => CreadoEn.ToLocalTime().ToString("dd/MM HH:mm:ss");

    public string TerminalOIpTexto
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Terminal) && !string.IsNullOrWhiteSpace(Ip))
                return $"{Terminal} · {Ip}";
            if (!string.IsNullOrWhiteSpace(Terminal)) return Terminal;
            if (!string.IsNullOrWhiteSpace(Ip)) return Ip;
            return "—";
        }
    }

    public string AccionLegible => Accion switch
    {
        "QUITAR_ITEM_CARRITO" => "Ítem quitado",
        "VACIAR_CARRITO" => "Carrito vaciado",
        "ABRIR_CAJON_MANUAL" => "Cajón manual",
        "AUTORIZACION_SUPERVISOR" => "PIN autorizado",
        "PIN_SUPERVISOR_FALLIDO" => "PIN fallido",
        "ANULAR_VENTA" => "Venta anulada",
        "DEVOLUCION_VENTA" => "Devolución",
        "DIFERENCIA_ARQUEO_CAJA" => "Dif. arqueo",
        "EGRESO_CAJA_MANUAL" => "Egreso caja",
        "DESCUENTO_ALTO_VENTA" => "Desc. >10%",
        "BAJA_PRECIO_PRODUCTO" => "Baja de precio",
        "BAJA_PRODUCTO" => "Baja producto",
        "AJUSTE_STOCK_NEGATIVO" => "Stock - / Merma",
        "AJUSTE_CREDITO_CLIENTE" => "Crédito Cta.Cte.",
        "VENTA_STOCK_NEGATIVO" => "Venta sin stock",
        "LOGIN_FALLIDO" => "Login fallido",
        "LOGIN_BLOQUEADO" => "Cuenta bloqueada",
        "LOGIN_EXITOSO" => "Login OK",
        "CONFIGURAR_PIN" => "PIN cambiado",
        "CONFIGURAR_PIN_ADMIN" => "PIN asignado (Admin)",
        _ => Accion
    };

    public string BadgeBgHex => Accion switch
    {
        "PIN_SUPERVISOR_FALLIDO" or "DIFERENCIA_ARQUEO_CAJA" or "ANULAR_VENTA"
            or "BAJA_PRECIO_PRODUCTO" or "LOGIN_BLOQUEADO" or "AJUSTE_CREDITO_CLIENTE" => "#450A0A",
        "QUITAR_ITEM_CARRITO" or "VACIAR_CARRITO" or "ABRIR_CAJON_MANUAL"
            or "DEVOLUCION_VENTA" or "EGRESO_CAJA_MANUAL" or "DESCUENTO_ALTO_VENTA"
            or "AJUSTE_STOCK_NEGATIVO" or "VENTA_STOCK_NEGATIVO" or "LOGIN_FALLIDO" => "#451A03",
        _ => "#082F49"
    };

    public string BadgeFgHex => Accion switch
    {
        "PIN_SUPERVISOR_FALLIDO" or "DIFERENCIA_ARQUEO_CAJA" or "ANULAR_VENTA"
            or "BAJA_PRECIO_PRODUCTO" or "LOGIN_BLOQUEADO" or "AJUSTE_CREDITO_CLIENTE" => "#FCA5A5",
        "QUITAR_ITEM_CARRITO" or "VACIAR_CARRITO" or "ABRIR_CAJON_MANUAL"
            or "DEVOLUCION_VENTA" or "EGRESO_CAJA_MANUAL" or "DESCUENTO_ALTO_VENTA"
            or "AJUSTE_STOCK_NEGATIVO" or "VENTA_STOCK_NEGATIVO" or "LOGIN_FALLIDO" => "#FCD34D",
        _ => "#7DD3FC"
    };
}
