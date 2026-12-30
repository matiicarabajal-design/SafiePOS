using Microsoft.AspNetCore.RateLimiting;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Auth;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class AuthController : ControllerBase
{
    private const int MaxIntentosLogin = 5;
    private static readonly TimeSpan DuracionBloqueoLogin = TimeSpan.FromMinutes(15);

    private readonly IAuthRepository _repository;
    private readonly IConfiguration _config;
    private readonly AuditoriaService _auditoria;

    public AuthController(IAuthRepository repository, IConfiguration config, AuditoriaService auditoria)
    {
        _repository = repository;
        _config = config;
        _auditoria = auditoria;
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting("auth-strict")]
    public async Task<IActionResult> Login([FromBody] LoginRequestDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
            return BadRequest(new { mensaje = "Usuario y contraseña son obligatorios." });

        var username = dto.Username.Trim();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var usuario = await _repository.ObtenerPorUsernameAsync(username);
        if (usuario is null || !usuario.Activo)
        {
            await _auditoria.RegistrarAsync(null, username, "LOGIN_FALLIDO", "USUARIOS", detalle: "Usuario inexistente o inactivo", ipOrigen: ip);
            return Unauthorized(new { mensaje = "Credenciales inválidas." });
        }

        if (usuario.BloqueadoHasta.HasValue && usuario.BloqueadoHasta.Value > DateTimeOffset.UtcNow)
        {
            var minutosRestantes = Math.Max(1, (int)Math.Ceiling((usuario.BloqueadoHasta.Value - DateTimeOffset.UtcNow).TotalMinutes));
            await _auditoria.RegistrarAsync(usuario.Id, usuario.Username, "LOGIN_BLOQUEADO", "USUARIOS", usuario.Id.ToString(),
                $"Intento sobre cuenta bloqueada ({minutosRestantes} min restantes)", ipOrigen: ip);
            return StatusCode(StatusCodes.Status423Locked,
                new { mensaje = $"Cuenta bloqueada temporalmente por múltiples intentos fallidos. Reintentá en {minutosRestantes} min o pedí desbloqueo a un administrador." });
        }

        bool passwordValida;
        try
        {
            passwordValida = BCrypt.Net.BCrypt.Verify(dto.Password, usuario.PasswordHash);
        }
        catch
        {
            passwordValida = false;
        }

        if (!passwordValida)
        {
            var (intentos, bloqueadoHasta) = await _repository.RegistrarIntentoFallidoAsync(usuario.Id, MaxIntentosLogin, DuracionBloqueoLogin);
            await _auditoria.RegistrarAsync(usuario.Id, usuario.Username, "LOGIN_FALLIDO", "USUARIOS", usuario.Id.ToString(),
                $"Contraseña incorrecta (intento {intentos}/{MaxIntentosLogin})", ipOrigen: ip);

            if (bloqueadoHasta.HasValue && bloqueadoHasta.Value > DateTimeOffset.UtcNow)
            {
                return StatusCode(StatusCodes.Status423Locked,
                    new { mensaje = "Cuenta bloqueada temporalmente por múltiples intentos fallidos. Esperá 15 minutos o pedí desbloqueo a un administrador." });
            }

            return Unauthorized(new { mensaje = "Credenciales inválidas." });
        }

        if (usuario.IntentosFallidos > 0 || usuario.BloqueadoHasta.HasValue)
            await _repository.ResetearIntentosFallidosAsync(usuario.Id);

        await _auditoria.RegistrarAsync(usuario.Id, usuario.Username, "LOGIN_EXITOSO", "USUARIOS", usuario.Id.ToString(), ipOrigen: ip);

        var keyString = _config["Jwt:Key"]!;
        var issuer = _config["Jwt:Issuer"] ?? "SupermercadoERP";
        var audience = _config["Jwt:Audience"] ?? "SupermercadoERP.Clientes";
        var expiraMinutos = int.TryParse(_config["Jwt:ExpiraMinutos"], out var min) ? min : 480;

        var expiraEn = DateTimeOffset.UtcNow.AddMinutes(expiraMinutos);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, usuario.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.UniqueName, usuario.Username),
            new Claim(ClaimTypes.Role, usuario.Rol)
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(keyString));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiraEn.UtcDateTime,
            signingCredentials: creds
        );

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);

        return Ok(new LoginResponseDto(tokenString, usuario.Id, usuario.Username, usuario.Rol, expiraEn, usuario.DebeCambiarPassword));
    }

    [Authorize]
    [HttpPost("cambiar-mi-password")]
    public async Task<IActionResult> CambiarMiPassword([FromBody] CambiarMiPasswordDto dto)
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (!long.TryParse(raw, out var usuarioId))
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (string.IsNullOrWhiteSpace(dto.PasswordActual))
            return BadRequest(new { mensaje = "Ingresá tu contraseña actual." });

        var (pwdValida, pwdError) = PasswordPolicy.Validar(dto.NuevaPassword);
        if (!pwdValida)
            return BadRequest(new { mensaje = pwdError });

        if (string.Equals(dto.PasswordActual, dto.NuevaPassword, StringComparison.Ordinal))
            return BadRequest(new { mensaje = "La nueva contraseña debe ser distinta a la contraseña actual." });

        var usuario = await _repository.ObtenerPorIdAsync(usuarioId);
        if (usuario is null || !usuario.Activo)
            return Unauthorized(new { mensaje = "Usuario inexistente o inactivo." });

        bool actualValida;
        try
        {
            actualValida = BCrypt.Net.BCrypt.Verify(dto.PasswordActual, usuario.PasswordHash);
        }
        catch
        {
            actualValida = false;
        }

        if (!actualValida)
            return BadRequest(new { mensaje = "La contraseña actual es incorrecta." });

        var nuevoHash = BCrypt.Net.BCrypt.HashPassword(dto.NuevaPassword, workFactor: 11);
        await _repository.ActualizarPasswordHashAsync(usuarioId, nuevoHash, debeCambiarPassword: false);

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        await _auditoria.RegistrarAsync(usuario.Id, usuario.Username, "PASSWORD_CAMBIADA", "USUARIOS", usuario.Id.ToString(),
            "Cambio de contraseña completado por el usuario", ipOrigen: ip);

        return Ok(new { mensaje = "Contraseña actualizada correctamente." });
    }

    [Authorize(Roles = "ADMIN")]
    [HttpGet("usuarios")]
    public async Task<IActionResult> ObtenerUsuarios()
    {
        var usuarios = await _repository.ObtenerUsuariosAsync();
        return Ok(usuarios);
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPost("usuarios")]
    public async Task<IActionResult> CrearUsuario([FromBody] CrearUsuarioDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username))
            return BadRequest(new { mensaje = "Username obligatorio." });

        var (pwdValida, pwdError) = PasswordPolicy.Validar(dto.Password);
        if (!pwdValida)
            return BadRequest(new { mensaje = pwdError });

        var rol = dto.Rol.Trim().ToUpperInvariant();
        if (rol != "ADMIN" && rol != "SUPERVISOR" && rol != "CAJERO")
            return BadRequest("Rol inválido. Valores permitidos: ADMIN, SUPERVISOR, CAJERO.");

        var existente = await _repository.ObtenerPorUsernameAsync(dto.Username.Trim());
        if (existente is not null)
            return Conflict(new { mensaje = $"El usuario '{dto.Username}' ya existe." });

        var hash = BCrypt.Net.BCrypt.HashPassword(dto.Password, workFactor: 11);
        var id = await _repository.CrearUsuarioAsync(dto.Username.Trim(), hash, rol, debeCambiarPassword: true);
        if (id is null)
            return BadRequest(new { mensaje = $"No existe el rol '{rol}' en la base de datos." });

        return StatusCode(StatusCodes.Status201Created, new { id });
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPut("usuarios/{id:long}")]
    public async Task<IActionResult> ActualizarUsuario(long id, [FromBody] ActualizarUsuarioDto dto)
    {
        var rol = dto.Rol.Trim().ToUpperInvariant();
        if (rol != "ADMIN" && rol != "SUPERVISOR" && rol != "CAJERO")
            return BadRequest("Rol inválido. Valores permitidos: ADMIN, SUPERVISOR, CAJERO.");

        var actualizado = await _repository.ActualizarUsuarioAsync(id, rol, dto.Activo);
        if (!actualizado)
            return NotFound(new { mensaje = $"No existe usuario con ID {id} o rol inválido." });

        return NoContent();
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPut("usuarios/{id:long}/password")]
    public async Task<IActionResult> CambiarPassword(long id, [FromBody] string nuevaPassword)
    {
        var (pwdValida, pwdError) = PasswordPolicy.Validar(nuevaPassword);
        if (!pwdValida)
            return BadRequest(new { mensaje = pwdError });

        var hash = BCrypt.Net.BCrypt.HashPassword(nuevaPassword, workFactor: 11);
        var actualizado = await _repository.ActualizarPasswordHashAsync(id, hash, debeCambiarPassword: true);
        if (!actualizado)
            return NotFound(new { mensaje = $"No existe usuario con ID {id}." });

        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("requiere-setup")]
    public async Task<IActionResult> RequiereSetup()
    {
        var usuarios = await _repository.ObtenerUsuariosAsync();
        return Ok(new { requiereSetup = !usuarios.Any() });
    }

    [AllowAnonymous]
    [HttpPost("setup-inicial")]
    public async Task<IActionResult> SetupInicial([FromBody] LoginRequestDto dto)
    {
        var usuarios = await _repository.ObtenerUsuariosAsync();
        if (usuarios.Any())
            return Conflict(new { mensaje = "El sistema ya tiene usuarios configurados." });

        if (string.IsNullOrWhiteSpace(dto.Username))
            return BadRequest(new { mensaje = "Usuario obligatorio." });

        var (pwdValida, pwdError) = PasswordPolicy.Validar(dto.Password);
        if (!pwdValida)
            return BadRequest(new { mensaje = pwdError });

        var hash = BCrypt.Net.BCrypt.HashPassword(dto.Password, workFactor: 11);
        var id = await _repository.CrearUsuarioAsync(dto.Username.Trim(), hash, "ADMIN", debeCambiarPassword: false);
        if (id is null)
            return BadRequest(new { mensaje = "No existe el rol ADMIN en la base de datos." });

        return StatusCode(StatusCodes.Status201Created, new { id, username = dto.Username.Trim() });
    }
}
