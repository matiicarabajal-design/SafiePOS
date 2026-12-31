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
    public record ValidarPinRequest(
        string Pin,
        string Motivo,
        string? TerminalNombre = null,
        short? NumeroCaja = null,
        long? CajaId = null);

    [HttpPost("pin-supervisor")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> ConfigurarPin([FromBody] ConfigurarPinRequest req)
    {
        var uidStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(uidStr, out var uid))
            return Unauthorized();

        var errorValidacion = await ValidarPinYUnicidadAsync(req.Pin, uid);
        if (errorValidacion is not null)
            return errorValidacion;

        var pin = req.Pin.Trim();
        var hash = BCrypt.Net.BCrypt.HashPassword(pin);
        await _repository.ActualizarPinSupervisorAsync(uid, hash);

        var uname = User.Identity?.Name ?? "SUPERVISOR";
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        await _auditoria.RegistrarAsync(
            uid, uname, "CONFIGURAR_PIN", "USUARIOS", uid.ToString(),
            detalle: $"PIN personal de supervisor actualizado por {uname}",
            ipOrigen: ip);

        return Ok(new { mensaje = $"PIN personal de supervisor guardado para '{uname}'." });
    }

    [HttpPost("pin-supervisor/{usuarioId:long}")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ConfigurarPinDeUsuario(long usuarioId, [FromBody] ConfigurarPinRequest req)
    {
        var objetivo = await _repository.ObtenerUsuarioParaPinAsync(usuarioId);
        if (objetivo is null)
            return NotFound(new { mensaje = "Usuario no encontrado." });

        var rolNorm = objetivo.Rol.Trim().ToUpperInvariant();
        if (rolNorm is not ("ADMIN" or "SUPERVISOR"))
            return BadRequest(new { mensaje = $"Solo los usuarios con rol ADMIN o SUPERVISOR pueden tener PIN de autorización (el usuario '{objetivo.Username}' es {rolNorm})." });

        var errorValidacion = await ValidarPinYUnicidadAsync(req.Pin, usuarioId);
        if (errorValidacion is not null)
            return errorValidacion;

        var pin = req.Pin.Trim();
        var hash = BCrypt.Net.BCrypt.HashPassword(pin);
        await _repository.ActualizarPinSupervisorAsync(usuarioId, hash);

        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        long? adminId = long.TryParse(adminIdStr, out var aid) ? aid : null;
        var adminName = User.Identity?.Name ?? "ADMIN";
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        await _auditoria.RegistrarAsync(
            adminId, adminName, "CONFIGURAR_PIN_ADMIN", "USUARIOS", usuarioId.ToString(),
            detalle: $"ADMIN '{adminName}' configuró el PIN de supervisor de '{objetivo.Username}' ({rolNorm})",
            ipOrigen: ip);

        return Ok(new { mensaje = $"PIN de supervisor guardado para '{objetivo.Username}'." });
    }

    [HttpPost("autorizar-supervisor")]
    [EnableRateLimiting("auth-strict")]
    public async Task<IActionResult> AutorizarSupervisor([FromBody] ValidarPinRequest req)
    {
        var pin = (req.Pin ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(pin))
            return BadRequest(new { mensaje = "Ingresá el PIN de supervisor." });

        var cajeroIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        long.TryParse(cajeroIdStr, out var cajeroId);
        var cajeroNombre = User.Identity?.Name ?? "DESCONOCIDO";
        var motivo = string.IsNullOrWhiteSpace(req.Motivo) ? "Operación sensible" : req.Motivo.Trim();
        var terminalTexto = FormatearTerminalAuditoria(req.TerminalNombre, req.NumeroCaja);
        var entidadId = req.CajaId.HasValue
            ? $"caja:{req.CajaId.Value}"
            : (req.NumeroCaja.HasValue ? $"caja_nro:{req.NumeroCaja.Value}" : null);
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var supervisores = await _repository.ObtenerSupervisoresConPinAsync();
        foreach (var sup in supervisores)
        {
            if (BCrypt.Net.BCrypt.Verify(pin, sup.PinHash))
            {
                var supToken = _supervisorTokens.Emitir(cajeroId, sup.Id, sup.Username);

                await _auditoria.RegistrarAsync(
                    sup.Id, sup.Username, "AUTORIZACION_SUPERVISOR", "OPERACION_POS",
                    entidadId: entidadId,
                    detalle: $"Supervisor '{sup.Username}' autorizó a cajero '{cajeroNombre}' | Operación: {motivo}",
                    terminalNombre: terminalTexto,
                    ipOrigen: ip);
                return Ok(new { autorizado = true, supervisor = sup.Username, token = supToken });
            }
        }

        await _auditoria.RegistrarAsync(
            cajeroId > 0 ? cajeroId : null, cajeroNombre, "PIN_SUPERVISOR_FALLIDO", "OPERACION_POS",
            entidadId: entidadId,
            detalle: $"Cajero '{cajeroNombre}' ingresó PIN de supervisor inválido | Intento: {motivo}",
            terminalNombre: terminalTexto,
            ipOrigen: ip);
        return Unauthorized(new { autorizado = false, mensaje = "PIN de supervisor inválido." });
    }

    private async Task<IActionResult?> ValidarPinYUnicidadAsync(string? rawPin, long targetUsuarioId)
    {
        var pin = (rawPin ?? string.Empty).Trim();
        if (pin.Length < 4 || pin.Length > 10 || !pin.All(char.IsDigit))
            return BadRequest(new { mensaje = "El PIN debe tener entre 4 y 10 dígitos numéricos." });

        var supervisores = await _repository.ObtenerSupervisoresConPinAsync(incluirInactivos: true);
        foreach (var otro in supervisores)
        {
            if (otro.Id == targetUsuarioId) continue;
            if (BCrypt.Net.BCrypt.Verify(pin, otro.PinHash))
            {
                return Conflict(new
                {
                    mensaje = "Ese PIN ya está asignado a otro supervisor/administrador. Elegí un PIN distinto para identificar con precisión cada autorización."
                });
            }
        }

        return null;
    }

    private static string? FormatearTerminalAuditoria(string? terminalNombre, short? numeroCaja)
    {
        var nombre = terminalNombre?.Trim();
        if (!string.IsNullOrWhiteSpace(nombre) && numeroCaja is > 0)
        {
            return nombre.Contains($"#{numeroCaja.Value}", StringComparison.OrdinalIgnoreCase)
                ? nombre
                : $"{nombre} (Caja #{numeroCaja.Value})";
        }
        if (!string.IsNullOrWhiteSpace(nombre))
            return nombre;
        if (numeroCaja is > 0)
            return $"Caja #{numeroCaja.Value}";
        return null;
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
