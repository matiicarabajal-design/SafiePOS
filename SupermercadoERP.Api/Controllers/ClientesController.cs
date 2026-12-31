using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Clientes;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
public class ClientesController : ControllerBase
{
    private readonly IClienteRepository _repository;
    private readonly AuditoriaService? _auditoria;

    public ClientesController(IClienteRepository repository, AuditoriaService? auditoria = null)
    {
        _repository = repository;
        _auditoria = auditoria;
    }

    private long? ObtenerUsuarioIdDesdeToken()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> ObtenerTodos([FromQuery] bool incluirInactivos = false, [FromQuery] string? buscar = null)
    {
        var clientes = await _repository.ObtenerTodosAsync(incluirInactivos, buscar);
        return Ok(clientes);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("resumen")]
    public async Task<IActionResult> ObtenerResumen()
    {
        var resumen = await _repository.ObtenerResumenAsync();
        return Ok(resumen);
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> ObtenerPorId(long id)
    {
        var cliente = await _repository.ObtenerPorIdAsync(id);
        return cliente is null
            ? NotFound(new { mensaje = $"No existe un cliente con ID {id}." })
            : Ok(cliente);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearClienteDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Nombre))
            return BadRequest(new { mensaje = "El nombre del cliente es obligatorio." });

        if (dto.LimiteCredito < 0)
            return BadRequest(new { mensaje = "El límite de crédito no puede ser negativo." });

        var id = await _repository.CrearAsync(dto);
        return CreatedAtAction(nameof(ObtenerPorId), new { id }, new { id });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Actualizar(long id, [FromBody] ActualizarClienteDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Nombre))
            return BadRequest(new { mensaje = "El nombre del cliente es obligatorio." });

        if (dto.LimiteCredito < 0)
            return BadRequest(new { mensaje = "El límite de crédito no puede ser negativo." });

        try
        {
            var actualizado = await _repository.ActualizarAsync(id, dto);
            if (!actualizado)
                return NotFound(new { mensaje = $"No existe un cliente con ID {id}." });

            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Eliminar(long id)
    {
        try
        {
            var eliminado = await _repository.EliminarAsync(id);
            if (!eliminado)
                return NotFound(new { mensaje = $"No existe un cliente con ID {id}." });

            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { mensaje = ex.Message });
        }
    }

    [HttpGet("{id:long}/movimientos")]
    public async Task<IActionResult> ObtenerMovimientos(long id, [FromQuery] int limite = 100)
    {
        var movs = await _repository.ObtenerMovimientosAsync(id, limite);
        return Ok(movs);
    }

    [HttpGet("{id:long}/comprobantes-pendientes")]
    public async Task<IActionResult> ObtenerComprobantesPendientes(long id)
    {
        var pend = await _repository.ObtenerComprobantesPendientesAsync(id);
        return Ok(pend);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("{id:long}/pagos")]
    public async Task<IActionResult> RegistrarPago(long id, [FromBody] RegistrarPagoClienteRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.Monto <= 0)
            return BadRequest(new { mensaje = "El monto del pago debe ser mayor a cero." });

        try
        {
            var res = await _repository.RegistrarPagoAsync(new RegistrarPagoClienteDto(
                ClienteId: id,
                UsuarioId: usuarioId.Value,
                Monto: dto.Monto,
                MedioPagoId: dto.MedioPagoId,
                CajaId: dto.CajaId,
                Descripcion: dto.Descripcion,
                Imputaciones: dto.Imputaciones
            ));
            return StatusCode(StatusCodes.Status201Created, res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPost("{id:long}/ajustar-saldo")]
    public async Task<IActionResult> AjustarSaldo(long id, [FromBody] AjustarSaldoClienteRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.Monto <= 0)
            return BadRequest(new { mensaje = "El monto del ajuste debe ser mayor a cero." });

        if (string.IsNullOrWhiteSpace(dto.Descripcion))
            return BadRequest(new { mensaje = "La descripción del ajuste es obligatoria." });

        try
        {
            var res = await _repository.AjustarSaldoAsync(id, usuarioId.Value, dto.Tipo, dto.Monto, dto.Descripcion);
            if (_auditoria is not null)
            {
                var uname = User.Identity?.Name ?? "ADMIN";
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                var tipoNorm = dto.Tipo.Trim().ToUpperInvariant();
                var accion = tipoNorm == "AJUSTE_CREDITO" ? "AJUSTE_CREDITO_CLIENTE" : "AJUSTE_DEBITO_CLIENTE";
                await _auditoria.RegistrarAsync(
                    usuarioId, uname, accion, "CLIENTES", id.ToString(),
                    detalle: $"'{uname}' registró {tipoNorm} de ${dto.Monto:N2} en Cliente #{id} (saldo ${res.SaldoAnterior:N2} -> ${res.SaldoPosterior:N2}) | Motivo: {dto.Descripcion}",
                    ipOrigen: ip);
            }
            return StatusCode(StatusCodes.Status201Created, res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }
}
