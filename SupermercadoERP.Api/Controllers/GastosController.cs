using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Gastos;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/gastos")]
[Authorize(Roles = "ADMIN")]
public class GastosController : ControllerBase
{
    private readonly IGastoRepository _repository;

    public GastosController(IGastoRepository repository)
    {
        _repository = repository;
    }

    private long? ObtenerUsuarioId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> Listar([FromQuery] string? desde = null, [FromQuery] string? hasta = null)
    {
        var (d, h) = ResolverRango(desde, hasta);
        var lista = await _repository.ListarAsync(d, h);
        return Ok(lista);
    }

    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearGastoOperativoDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Descripcion))
            return BadRequest(new { mensaje = "La descripción del gasto es obligatoria." });
        if (dto.Monto <= 0m)
            return BadRequest(new { mensaje = "El monto del gasto debe ser mayor a cero." });

        var uid = ObtenerUsuarioId();
        if (uid is null) return Unauthorized();

        var id = await _repository.CrearAsync(uid.Value, dto);
        return StatusCode(StatusCodes.Status201Created, new { id, mensaje = "Gasto operativo registrado." });
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Eliminar(long id)
    {
        var ok = await _repository.EliminarAsync(id);
        if (!ok) return NotFound(new { mensaje = "Gasto no encontrado." });
        return Ok(new { mensaje = "Gasto eliminado." });
    }

    [HttpGet("resultado-neto")]
    public async Task<IActionResult> ObtenerResultadoNeto([FromQuery] string? desde = null, [FromQuery] string? hasta = null)
    {
        var (d, h) = ResolverRango(desde, hasta);
        var res = await _repository.ObtenerResultadoNetoAsync(d, h);
        return Ok(res);
    }

    private static (DateOnly Desde, DateOnly Hasta) ResolverRango(string? desde, string? hasta)
    {
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        var d = DateOnly.TryParse(desde, out var parsedD) ? parsedD : new DateOnly(hoy.Year, hoy.Month, 1);
        var h = DateOnly.TryParse(hasta, out var parsedH) ? parsedH : hoy;
        return d <= h ? (d, h) : (h, d);
    }
}
