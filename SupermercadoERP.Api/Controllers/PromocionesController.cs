using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Promociones;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/promociones")]
[Authorize]
public class PromocionesController : ControllerBase
{
    private readonly IPromocionRepository _repository;

    public PromocionesController(IPromocionRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("listas")]
    public async Task<IActionResult> ListarListasPrecios()
    {
        var res = await _repository.ListarListasPreciosAsync();
        return Ok(res);
    }

    [HttpPost("listas")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> CrearListaPrecio([FromBody] CrearListaPrecioDto req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { mensaje = "El nombre de la lista es obligatorio." });

        var id = await _repository.CrearListaPrecioAsync(req);
        return Ok(new { id, req.Nombre, req.AjustePorcentaje });
    }

    [HttpDelete("listas/{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> DesactivarListaPrecio(long id)
    {
        var ok = await _repository.DesactivarListaPrecioAsync(id);
        if (!ok) return NotFound(new { mensaje = "Lista de precios no encontrada." });
        return Ok(new { id, activa = false });
    }

    [HttpGet]
    public async Task<IActionResult> ListarPromociones()
    {
        var res = await _repository.ListarPromocionesAsync();
        return Ok(res);
    }

    [HttpPost]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> CrearPromocion([FromBody] CrearPromocionDto req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { mensaje = "El nombre de la promoción es obligatorio." });

        var id = await _repository.CrearPromocionAsync(req);
        return Ok(new { id, req.Nombre });
    }

    [HttpDelete("{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> DesactivarPromocion(long id)
    {
        var ok = await _repository.DesactivarPromocionAsync(id);
        if (!ok) return NotFound(new { mensaje = "Promoción no encontrada." });
        return Ok(new { id, activa = false });
    }

    [HttpGet("combos")]
    public async Task<IActionResult> ListarCombos()
    {
        var res = await _repository.ListarCombosAsync();
        return Ok(res);
    }

    [HttpPost("combos")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> CrearCombo([FromBody] CrearPromocionComboDto req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { mensaje = "El nombre del combo/promoción es obligatorio." });

        try
        {
            var id = await _repository.CrearComboAsync(req);
            return Ok(new { id, req.Nombre, req.Tipo });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [HttpDelete("combos/{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> DesactivarCombo(long id)
    {
        var ok = await _repository.DesactivarComboAsync(id);
        if (!ok) return NotFound(new { mensaje = "Combo no encontrado." });
        return Ok(new { id, activo = false });
    }

    [HttpPost("combos/evaluar")]
    public async Task<IActionResult> EvaluarCombos([FromBody] List<CarritoLineaComboInput> lineas)
    {
        var combos = await _repository.ListarCombosAsync();
        var res = PromocionComboMotor.Evaluar(lineas ?? [], combos, DateOnly.FromDateTime(DateTime.Today));
        return Ok(res);
    }
}
