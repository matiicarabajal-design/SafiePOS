using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Bultos;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
public class BultosController : ControllerBase
{
    private readonly IBultoRepository _repository;

    public BultosController(IBultoRepository repository)
    {
        _repository = repository;
    }

    [HttpGet]
    public async Task<IActionResult> Listar()
    {
        var lista = await _repository.ListarActivosAsync();
        return Ok(lista);
    }

    [HttpGet("buscar/{codigo}")]
    public async Task<IActionResult> BuscarPorCodigo(string codigo)
    {
        var bulto = await _repository.BuscarPorCodigoAsync(codigo);
        if (bulto is null) return NotFound();
        return Ok(bulto);
    }

    [HttpPost]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Crear([FromBody] CrearBultoDto req)
    {
        if (string.IsNullOrWhiteSpace(req.CodigoBulto) || string.IsNullOrWhiteSpace(req.NombreBulto))
            return BadRequest(new { mensaje = "Código y nombre del bulto son obligatorios." });
        if (req.UnidadesPorBulto <= 0)
            return BadRequest(new { mensaje = "Las unidades por bulto deben ser mayores a 0." });

        var id = await _repository.CrearAsync(req);
        return Ok(new { id, mensaje = "Bulto/pack creado correctamente." });
    }

    [HttpDelete("{id:long}")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> Eliminar(long id)
    {
        var eliminado = await _repository.DesactivarAsync(id);
        if (!eliminado) return NotFound();
        return Ok(new { mensaje = "Bulto desactivado." });
    }
}
