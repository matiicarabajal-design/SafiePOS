using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Proveedores;

namespace SupermercadoERP.Api.Controllers;

[Authorize(Roles = "ADMIN,SUPERVISOR")]
[ApiController]
[Route("api/v1/[controller]")]
public class ProveedoresController : ControllerBase
{
    private readonly IProveedorRepository _repository;
    private readonly IProveedorCuentaRepository _cuentaRepository;

    public ProveedoresController(IProveedorRepository repository, IProveedorCuentaRepository cuentaRepository)
    {
        _repository = repository;
        _cuentaRepository = cuentaRepository;
    }

    private long? ObtenerUsuarioId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> ObtenerTodos()
    {
        var lista = await _repository.ObtenerTodosAsync();
        return Ok(lista);
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> ObtenerPorId(long id)
    {
        var prov = await _repository.ObtenerPorIdAsync(id);
        if (prov is null)
            return NotFound(new { mensaje = $"No existe un proveedor con ID {id}." });

        return Ok(prov);
    }

    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearProveedorDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.RazonSocial))
            return BadRequest("La razón social es obligatoria.");

        var id = await _repository.CrearAsync(dto);
        return CreatedAtAction(nameof(ObtenerPorId), new { id }, new { id });
    }

    [HttpPut("{id:long}")]
    public async Task<IActionResult> Actualizar(long id, [FromBody] ActualizarProveedorDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.RazonSocial))
            return BadRequest("La razón social es obligatoria.");

        var actualizado = await _repository.ActualizarAsync(id, dto);
        if (!actualizado)
            return NotFound(new { mensaje = $"No existe un proveedor con ID {id}." });

        return NoContent();
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Eliminar(long id)
    {
        var eliminado = await _repository.EliminarAsync(id);
        if (!eliminado)
            return NotFound(new { mensaje = $"No existe un proveedor con ID {id}." });

        return NoContent();
    }

    [HttpGet("{id:long}/cuenta")]
    public async Task<IActionResult> ObtenerCuentaCorriente(long id, [FromQuery] int limite = 50)
    {
        var cuenta = await _cuentaRepository.ObtenerCuentaAsync(id, limite);
        if (cuenta is null)
            return NotFound(new { mensaje = $"No existe un proveedor con ID {id}." });
        return Ok(cuenta);
    }

    [HttpPost("{id:long}/pagos")]
    public async Task<IActionResult> RegistrarPago(long id, [FromBody] RegistrarPagoProveedorDto dto)
    {
        var uid = ObtenerUsuarioId();
        if (uid is null) return Unauthorized();
        var saldoRestante = await _cuentaRepository.RegistrarPagoAsync(id, uid.Value, dto);
        return Ok(new { proveedorId = id, saldoRestante, mensaje = $"Pago registrado. Saldo pendiente: ${saldoRestante:N2}" });
    }

    [HttpGet("vencimientos")]
    public async Task<IActionResult> ObtenerVencimientos()
    {
        var lista = await _cuentaRepository.ObtenerVencimientosPendientesAsync();
        return Ok(lista);
    }
}
