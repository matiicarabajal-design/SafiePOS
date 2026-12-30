using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Recepcion;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/recepcion")]
[Authorize(Roles = "ADMIN,SUPERVISOR")]
public class RecepcionController : ControllerBase
{
    private readonly IRecepcionRepository _repository;

    public RecepcionController(IRecepcionRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("buscar")]
    public async Task<IActionResult> BuscarPorCodigo([FromQuery] string codigo, [FromQuery] long sucursalId = 1)
    {
        var cod = (codigo ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cod))
            return BadRequest(new { mensaje = "Ingresá o escaneá un código de barras." });

        var prod = await _repository.BuscarPorCodigoAsync(cod, sucursalId);
        if (prod is null)
            return NotFound(new { encontrado = false });

        return Ok(new
        {
            encontrado = true,
            prod.Id,
            prod.CodigoBarras,
            prod.Descripcion,
            prod.Marca,
            prod.CostoUnitario,
            prod.IvaPorcentaje,
            prod.ImpuestoProvincialPorcentaje,
            prod.MargenPorcentaje,
            prod.PrecioVenta,
            prod.StockActual,
            prod.CategoriaId,
            prod.UnidadMedida,
            prod.StockMinimo
        });
    }

    [HttpGet("generar-codigo")]
    public async Task<IActionResult> GenerarCodigoInterno()
    {
        var ean13 = await _repository.GenerarCodigoInternoEan13Async();
        if (ean13 is null)
            return StatusCode(500, new { mensaje = "No se pudo generar un código interno único." });

        return Ok(new { codigoBarras = ean13 });
    }

    [HttpPost("registrar")]
    public async Task<IActionResult> RegistrarRecepcion([FromBody] RegistrarRecepcionDto req)
    {
        if (string.IsNullOrWhiteSpace(req.CodigoBarras))
            return BadRequest(new { mensaje = "El código de barras es obligatorio (escaneá uno o generá uno interno)." });
        if (string.IsNullOrWhiteSpace(req.Descripcion))
            return BadRequest(new { mensaje = "La descripción del producto es obligatoria." });
        if (req.CantidadRecibida < 0)
            return BadRequest(new { mensaje = "La cantidad recibida no puede ser negativa." });
        if (req.CostoUnitario <= 0)
            return BadRequest(new { mensaje = "El costo unitario debe ser mayor a 0." });
        if (req.ImpuestoProvincialPorcentaje < 0 || req.MargenPorcentaje < 0)
            return BadRequest(new { mensaje = "Los impuestos y el margen no pueden ser negativos." });
        if (req.StockMinimo.HasValue && req.StockMinimo.Value < 0)
            return BadRequest(new { mensaje = "El stock mínimo no puede ser negativo." });

        var uidStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        long usuarioId = long.TryParse(uidStr, out var parsedUid) ? parsedUid : 1;

        var res = await _repository.RegistrarAsync(req, usuarioId);
        return Ok(res);
    }
}
