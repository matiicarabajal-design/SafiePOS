using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Tarjetas;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
public class TarjetasController : ControllerBase
{
    private readonly ITarjetaRepository _repository;

    public TarjetasController(ITarjetaRepository repository)
    {
        _repository = repository;
    }

    [HttpGet]
    public async Task<IActionResult> Listar([FromQuery] bool incluirInactivas = false)
    {
        var mostrarInactivas = incluirInactivas && User.IsInRole("ADMIN");
        var lista = await _repository.ListarAsync(mostrarInactivas);
        return Ok(lista);
    }

    [HttpPost]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Crear([FromBody] GuardarTarjetaDto req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { mensaje = "El nombre de la tarjeta/sub-medio es obligatorio." });
        if (req.DescuentoPorcentaje < 0 || req.DescuentoPorcentaje > 100)
            return BadRequest(new { mensaje = "El descuento debe estar entre 0 y 100%." });

        var id = await _repository.CrearAsync(req);
        return Ok(new { id, mensaje = "Tarjeta/sub-medio creado correctamente." });
    }

    [HttpPut("{id:long}")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Actualizar(long id, [FromBody] GuardarTarjetaDto req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { mensaje = "El nombre es obligatorio." });
        if (req.DescuentoPorcentaje < 0 || req.DescuentoPorcentaje > 100)
            return BadRequest(new { mensaje = "El descuento debe estar entre 0 y 100%." });

        var actualizado = await _repository.ActualizarAsync(id, req);
        if (!actualizado)
            return NotFound(new { mensaje = "Tarjeta/sub-medio no encontrado." });

        return Ok(new { mensaje = "Tarjeta/sub-medio actualizado." });
    }

    [HttpDelete("{id:long}")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Desactivar(long id)
    {
        var ok = await _repository.DesactivarAsync(id);
        if (!ok)
            return NotFound(new { mensaje = "Tarjeta/sub-medio no encontrado." });

        return Ok(new { mensaje = "Tarjeta/sub-medio desactivado." });
    }

    [HttpGet("resumen")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ObtenerResumen([FromQuery] string? desde = null, [FromQuery] string? hasta = null)
    {
        var fechaDesde = DateOnly.TryParse(desde, out var d) ? d : DateOnly.FromDateTime(DateTime.Today);
        var fechaHasta = DateOnly.TryParse(hasta, out var h) ? h : fechaDesde;

        var lista = await _repository.ObtenerResumenAsync(fechaDesde, fechaHasta);
        return Ok(new
        {
            desde = fechaDesde.ToString("yyyy-MM-dd"),
            hasta = fechaHasta.ToString("yyyy-MM-dd"),
            totalOperaciones = lista.Sum(x => x.CantidadOperaciones),
            montoTotal = lista.Sum(x => x.MontoTotal),
            detalle = lista
        });
    }
}
