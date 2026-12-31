using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Stock;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
public class StockController : ControllerBase
{
    private static readonly HashSet<string> TiposValidos =
        ["VENTA", "COMPRA", "AJUSTE", "MERMA", "DEVOLUCION"];

    private readonly IStockRepository _repository;
    private readonly AuditoriaService? _auditoria;

    public StockController(IStockRepository repository, AuditoriaService? auditoria = null)
    {
        _repository = repository;
        _auditoria = auditoria;
    }

    [HttpGet("{sucursalId:long}/{productoId:long}")]
    public async Task<IActionResult> ObtenerStock(long sucursalId, long productoId)
    {
        var stock = await _repository.ObtenerStockAsync(sucursalId, productoId);
        if (stock is null)
            return NotFound(new { mensaje = $"No hay registro de stock para sucursal {sucursalId} y producto {productoId}." });

        return Ok(stock);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("movimientos/producto/{productoId:long}")]
    public async Task<IActionResult> ObtenerMovimientos(long productoId)
    {
        var movimientos = await _repository.ObtenerMovimientosPorProductoAsync(productoId);
        return Ok(movimientos);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("movimientos")]
    public async Task<IActionResult> RegistrarMovimiento([FromBody] RegistrarMovimientoStockDto dto)
    {
        var tipo = dto.Tipo.Trim().ToUpperInvariant();
        if (!TiposValidos.Contains(tipo))
            return BadRequest($"Tipo inválido. Valores permitidos: {string.Join(", ", TiposValidos)}.");

        if (dto.Cantidad == 0)
            return BadRequest("La cantidad no puede ser cero.");

        var dtoNormalizado = dto with { Tipo = tipo };
        var id = await _repository.RegistrarMovimientoAsync(dtoNormalizado);

        if (_auditoria is not null && (dto.Cantidad < 0m || tipo == "MERMA"))
        {
            var rawUid = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
            long? uid = long.TryParse(rawUid, out var parsed) ? parsed : null;
            var uname = User.Identity?.Name ?? "SUPERVISOR";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            await _auditoria.RegistrarAsync(
                uid, uname, "AJUSTE_STOCK_NEGATIVO", "STOCK", dto.ProductoId.ToString(),
                detalle: $"'{uname}' registró {tipo} de {dto.Cantidad:0.###} u. en Producto #{dto.ProductoId} | Motivo: {dto.Motivo ?? "(sin motivo)"}",
                ipOrigen: ip);
        }

        return CreatedAtAction(nameof(ObtenerMovimientos), new { productoId = dto.ProductoId }, new { id });
    }
}
