using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Lotes;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/lotes")]
[Authorize]
public class LotesController : ControllerBase
{
    private readonly ILoteRepository _repository;

    public LotesController(ILoteRepository repository)
    {
        _repository = repository;
    }

    public record ConfigAlertaVencimientoRequest(int DiasAlerta);

    [HttpPost]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Crear([FromBody] CrearLoteDto req)
    {
        if (string.IsNullOrWhiteSpace(req.NumeroLote) || req.CantidadActual < 0)
            return BadRequest(new { mensaje = "Número de lote y cantidad válida son obligatorios." });

        var id = await _repository.CrearAsync(req);
        return Ok(new { id, req.NumeroLote, req.FechaVencimiento });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("alerta-config")]
    public async Task<IActionResult> ObtenerAlertaConfig()
    {
        var dias = await _repository.ObtenerDiasAlertaAsync();
        return Ok(new { diasAlerta = dias });
    }

    [HttpPut("alerta-config")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> GuardarAlertaConfig([FromBody] ConfigAlertaVencimientoRequest req)
    {
        if (req.DiasAlerta < 1 || req.DiasAlerta > 365)
            return BadRequest(new { mensaje = "Los días de anticipación deben estar entre 1 y 365." });

        await _repository.GuardarDiasAlertaAsync(req.DiasAlerta);
        return Ok(new { diasAlerta = req.DiasAlerta, mensaje = $"Alerta de vencimientos configurada en {req.DiasAlerta} días." });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("por-vencer")]
    public async Task<IActionResult> PorVencer([FromQuery] int? dias = null)
    {
        var lista = await _repository.ListarPorVencerAsync(dias);
        return Ok(lista);
    }

    [HttpDelete("{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Desactivar(long id)
    {
        var ok = await _repository.DesactivarAsync(id);
        if (!ok) return NotFound(new { mensaje = "Lote no encontrado." });
        return Ok(new { id, activo = false });
    }
}
