using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Inventario;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/inventario")]
[Authorize(Roles = "ADMIN,SUPERVISOR")]
public class InventarioController : ControllerBase
{
    private readonly IInventarioRepository _repository;

    public InventarioController(IInventarioRepository repository)
    {
        _repository = repository;
    }

    private long? ObtenerUsuarioId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return long.TryParse(raw, out var id) ? id : null;
    }

    public record AbrirInventarioRequest(long SucursalId = 1, string? Observaciones = null);

    [HttpGet("abierto")]
    public async Task<IActionResult> ObtenerAbierto([FromQuery] long sucursalId = 1)
    {
        var inv = await _repository.ObtenerAbiertoAsync(sucursalId);
        return inv is null ? NoContent() : Ok(inv);
    }

    [HttpGet("recientes")]
    public async Task<IActionResult> ListarRecientes([FromQuery] int limite = 20)
    {
        var lista = await _repository.ListarRecientesAsync(limite);
        return Ok(lista);
    }

    [HttpPost("abrir")]
    public async Task<IActionResult> Abrir([FromBody] AbrirInventarioRequest? req = null)
    {
        var uid = ObtenerUsuarioId();
        if (uid is null) return Unauthorized();
        var inv = await _repository.AbrirAsync(req?.SucursalId ?? 1, uid.Value, req?.Observaciones);
        return Ok(inv);
    }

    [HttpPost("{id:long}/contar")]
    public async Task<IActionResult> RegistrarConteo(long id, [FromBody] RegistrarConteoItemDto dto)
    {
        var inv = await _repository.RegistrarConteoAsync(id, dto);
        return Ok(inv);
    }

    [HttpPost("{id:long}/aplicar")]
    public async Task<IActionResult> Aplicar(long id)
    {
        var uid = ObtenerUsuarioId();
        if (uid is null) return Unauthorized();
        var res = await _repository.AplicarAsync(id, uid.Value);
        return Ok(res);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Cancelar(long id)
    {
        var ok = await _repository.CancelarAsync(id);
        if (!ok) return NotFound(new { mensaje = "No se encontró un inventario abierto con ese ID." });
        return Ok(new { mensaje = "Inventario físico cancelado." });
    }
}
