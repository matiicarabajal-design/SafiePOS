using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/lotes")]
[Authorize]
public class LotesController : ControllerBase
{
    private readonly IConfiguration _config;
    public LotesController(IConfiguration config) => _config = config;
    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

    public record CrearLoteRequest(
        long ProductoId, string NumeroLote, DateOnly FechaVencimiento,
        decimal CantidadActual, string? Observaciones);

    [HttpPost]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Crear([FromBody] CrearLoteRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.NumeroLote) || req.CantidadActual < 0)
            return BadRequest(new { error = "Número de lote y cantidad válida son obligatorios." });

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO public.lotes_productos (producto_id, numero_lote, fecha_vencimiento, cantidad_actual, observaciones)
            VALUES (@pid, @lote, @vto, @cant, @obs) RETURNING id;", conn);
        cmd.Parameters.AddWithValue("pid", req.ProductoId);
        cmd.Parameters.AddWithValue("lote", req.NumeroLote.Trim());
        cmd.Parameters.AddWithValue("vto", req.FechaVencimiento.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("cant", req.CantidadActual);
        cmd.Parameters.AddWithValue("obs", (object?)req.Observaciones ?? DBNull.Value);

        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        return Ok(new { id, req.NumeroLote, req.FechaVencimiento });
    }

    public record ConfigAlertaVencimientoRequest(int DiasAlerta);

    private async Task<int> ObtenerDiasAlertaConfigAsync(NpgsqlConnection conn)
    {
        const string sqlInit = """
            CREATE TABLE IF NOT EXISTS public.configuracion_alertas (
                id INT PRIMARY KEY,
                dias_alerta_vencimiento INT NOT NULL DEFAULT 30,
                actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
            INSERT INTO public.configuracion_alertas (id, dias_alerta_vencimiento)
            VALUES (1, 30)
            ON CONFLICT (id) DO NOTHING;
            """;
        await using (var cmdInit = new NpgsqlCommand(sqlInit, conn))
            await cmdInit.ExecuteNonQueryAsync();

        await using var cmdGet = new NpgsqlCommand(
            "SELECT dias_alerta_vencimiento FROM public.configuracion_alertas WHERE id = 1;", conn);
        var val = await cmdGet.ExecuteScalarAsync();
        return val is null || val == DBNull.Value ? 30 : Math.Clamp(Convert.ToInt32(val), 1, 365);
    }

    [HttpGet("alerta-config")]
    public async Task<IActionResult> ObtenerAlertaConfig()
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        var dias = await ObtenerDiasAlertaConfigAsync(conn);
        return Ok(new { diasAlerta = dias });
    }

    [HttpPut("alerta-config")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> GuardarAlertaConfig([FromBody] ConfigAlertaVencimientoRequest req)
    {
        if (req.DiasAlerta < 1 || req.DiasAlerta > 365)
            return BadRequest(new { error = "Los días de anticipación deben estar entre 1 y 365." });

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        _ = await ObtenerDiasAlertaConfigAsync(conn);

        await using var cmd = new NpgsqlCommand(
            "UPDATE public.configuracion_alertas SET dias_alerta_vencimiento = @d, actualizado_en = NOW() WHERE id = 1;", conn);
        cmd.Parameters.AddWithValue("d", req.DiasAlerta);
        await cmd.ExecuteNonQueryAsync();

        return Ok(new { diasAlerta = req.DiasAlerta, mensaje = $"Alerta de vencimientos configurada en {req.DiasAlerta} días." });
    }

    [HttpGet("por-vencer")]
    public async Task<IActionResult> PorVencer([FromQuery] int? dias = null)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        var diasEfectivos = dias.HasValue
            ? Math.Clamp(dias.Value, 1, 365)
            : await ObtenerDiasAlertaConfigAsync(conn);

        await using var cmd = new NpgsqlCommand(@"
            SELECT l.id, l.producto_id, p.descripcion, l.numero_lote, l.fecha_vencimiento,
                   l.cantidad_actual, (l.fecha_vencimiento - CURRENT_DATE) AS dias_restantes
            FROM public.lotes_productos l
            JOIN public.productos p ON p.id = l.producto_id
            WHERE l.activo = TRUE
              AND l.cantidad_actual > 0
              AND l.fecha_vencimiento <= CURRENT_DATE + (@dias * INTERVAL '1 day')
            ORDER BY l.fecha_vencimiento ASC;", conn);
        cmd.Parameters.AddWithValue("dias", diasEfectivos);

        var lista = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var diasRest = r.GetInt32(6);
            lista.Add(new
            {
                id = r.GetInt64(0),
                productoId = r.GetInt64(1),
                producto = r.GetString(2),
                numeroLote = r.GetString(3),
                fechaVencimiento = DateOnly.FromDateTime(r.GetDateTime(4)),
                cantidadActual = r.GetDecimal(5),
                diasRestantes = diasRest,
                vencido = diasRest < 0
            });
        }
        return Ok(lista);
    }

    [HttpDelete("{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Desactivar(long id)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.lotes_productos SET activo = FALSE WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        var filas = await cmd.ExecuteNonQueryAsync();
        if (filas == 0) return NotFound(new { mensaje = "Lote no encontrado." });
        return Ok(new { id, activo = false });
    }
}
