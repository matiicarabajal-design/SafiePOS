using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Seguridad;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/seguridad")]
[Authorize]
public class SeguridadController : ControllerBase
{
    private readonly ISeguridadRepository _repository;
    private readonly AuditoriaService _auditoria;
    private readonly SupervisorTokenService _supervisorTokens;

    public SeguridadController(
        ISeguridadRepository repository,
        AuditoriaService auditoria,
        SupervisorTokenService supervisorTokens)
    {
        _repository = repository;
        _auditoria = auditoria;
        _supervisorTokens = supervisorTokens;
    }

    public record ConfigurarPinRequest(string Pin);
    public record ValidarPinRequest(string Pin, string Motivo);

    [HttpPost("pin-supervisor")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> ConfigurarPin([FromBody] ConfigurarPinRequest req)
    {
        var pin = (req.Pin ?? string.Empty).Trim();
        if (pin.Length < 4 || pin.Length > 10 || !pin.All(char.IsDigit))
            return BadRequest(new { mensaje = "El PIN debe tener entre 4 y 10 dígitos numéricos." });

        var uidStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(uidStr, out var uid))
            return Unauthorized();

        var hash = BCrypt.Net.BCrypt.HashPassword(pin);
        await _repository.ActualizarPinSupervisorAsync(uid, hash);

        await _auditoria.RegistrarAsync(uid, User.Identity?.Name ?? "ADMIN", "CONFIGURAR_PIN", "USUARIOS", uid.ToString());
        return Ok(new { mensaje = "PIN de supervisor configurado correctamente." });
    }

    [HttpPost("autorizar-supervisor")]
    [EnableRateLimiting("auth-strict")]
    public async Task<IActionResult> AutorizarSupervisor([FromBody] ValidarPinRequest req)
    {
        var pin = (req.Pin ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(pin))
            return BadRequest(new { mensaje = "Ingresá el PIN de supervisor." });

        var supervisores = await _repository.ObtenerSupervisoresConPinAsync();
        foreach (var sup in supervisores)
        {
            if (BCrypt.Net.BCrypt.Verify(pin, sup.PinHash))
            {
                var cajeroIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
                long.TryParse(cajeroIdStr, out var cajeroId);
                var supToken = _supervisorTokens.Emitir(cajeroId, sup.Id, sup.Username);

                await _auditoria.RegistrarAsync(
                    sup.Id, sup.Username, "AUTORIZACION_SUPERVISOR", "OPERACION_POS",
                    detalle: $"Autorizado a {User.Identity?.Name}: {req.Motivo}");
                return Ok(new { autorizado = true, supervisor = sup.Username, token = supToken });
            }
        }

        await _auditoria.RegistrarAsync(
            null, User.Identity?.Name ?? "DESCONOCIDO", "PIN_SUPERVISOR_FALLIDO", "OPERACION_POS",
            detalle: $"Intento de PIN inválido para: {req.Motivo}");
        return Unauthorized(new { autorizado = false, mensaje = "PIN de supervisor inválido." });
    }

    [HttpPost("desbloquear/{usuarioId:long}")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> DesbloquearUsuario(long usuarioId)
    {
        var ok = await _repository.DesbloquearUsuarioAsync(usuarioId);
        if (!ok) return NotFound(new { mensaje = "Usuario no encontrado." });

        await _auditoria.RegistrarAsync(null, User.Identity?.Name ?? "ADMIN", "DESBLOQUEAR_USUARIO", "USUARIOS", usuarioId.ToString());
        return Ok(new { mensaje = "Usuario desbloqueado." });
    }
}
