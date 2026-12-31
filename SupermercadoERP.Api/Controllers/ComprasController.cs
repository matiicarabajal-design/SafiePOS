using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Compras;

namespace SupermercadoERP.Api.Controllers;

[Authorize(Roles = "ADMIN,SUPERVISOR")]
[ApiController]
[Route("api/v1/[controller]")]
public class ComprasController : ControllerBase
{
    private readonly ICompraRepository _repository;

    public ComprasController(ICompraRepository repository)
    {
        _repository = repository;
    }

    private long? ObtenerUsuarioIdDesdeToken()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> ObtenerRecientes([FromQuery] int limite = 50)
    {
        var compras = await _repository.ObtenerRecientesAsync(limite);
        return Ok(compras);
    }

    [HttpPost]
    public async Task<IActionResult> Registrar([FromBody] RegistrarCompraDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.Items.Count == 0)
            return BadRequest("La compra debe tener al menos un producto.");

        if (dto.Items.Any(i => i.Cantidad <= 0 || i.CostoUnitario < 0))
            return BadRequest("Todos los ítems deben tener cantidad mayor a cero y costo válido.");

        if (dto.Items.Any(i => i.NuevoPrecioVenta.HasValue && i.NuevoPrecioVenta.Value <= 0m))
            return BadRequest("Si actualizás el precio de venta desde la compra, debe ser mayor a cero.");

        var dtoConUsuario = dto with { UsuarioId = usuarioId.Value };
        var id = await _repository.RegistrarCompraAsync(dtoConUsuario);
        var total = dto.Items.Sum(i => i.Cantidad * i.CostoUnitario);
        var alertasMargen = await _repository.EvaluarAlertasMargenAsync(dto.Items.Select(i => i.ProductoId));
        var preciosActualizados = dto.Items.Count(i => i.NuevoPrecioVenta.HasValue && i.NuevoPrecioVenta.Value > 0m);

        return StatusCode(StatusCodes.Status201Created, new { id, total, preciosActualizados, alertasMargen });
    }
}
