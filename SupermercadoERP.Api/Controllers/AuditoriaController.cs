using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Auditoria;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/auditoria")]
[Authorize]
public class AuditoriaController : ControllerBase
{
    private readonly IAuditoriaRepository _repository;
    private readonly AuditoriaService _auditoria;

    public AuditoriaController(IAuditoriaRepository repository, AuditoriaService auditoria)
    {
        _repository = repository;
        _auditoria = auditoria;
    }

    public record RegistrarEventoRequest(
        string Accion,
        string Entidad,
        string? EntidadId,
        string? Detalle,
        string? TerminalNombre);

    [HttpPost]
    public async Task<IActionResult> Registrar([FromBody] RegistrarEventoRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Accion) || string.IsNullOrWhiteSpace(req.Entidad))
            return BadRequest(new { mensaje = "Accion y Entidad son obligatorios." });

        var uidClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        long? uid = long.TryParse(uidClaim, out var parsed) ? parsed : null;
        var uname = User.Identity?.Name ?? "DESCONOCIDO";
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        await _auditoria.RegistrarAsync(
            uid, uname, req.Accion.Trim().ToUpperInvariant(),
            req.Entidad.Trim().ToUpperInvariant(),
            req.EntidadId, req.Detalle, req.TerminalNombre, ip);

        return Ok(new { ok = true });
    }

    [HttpGet("resumen-hoy")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ResumenHoy()
    {
        var resumen = await _repository.ObtenerResumenHoyAsync();
        return Ok(resumen);
    }

    [HttpGet]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Listar(
        [FromQuery] int limite = 100,
        [FromQuery] string? accion = null,
        [FromQuery] string? buscar = null)
    {
        var lista = await _repository.ListarAsync(limite, accion, buscar);
        return Ok(lista);
    }
}
