using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Configuracion;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/configuracion")]
[Authorize]
public class ConfiguracionController : ControllerBase
{
    private readonly IConfiguracionOperativaRepository _repository;

    public ConfiguracionController(IConfiguracionOperativaRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("operativa")]
    public async Task<ActionResult<ConfiguracionOperativaDto>> ObtenerOperativa()
    {
        var cfg = await _repository.ObtenerAsync();
        return Ok(cfg);
    }

    [HttpPut("operativa")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> GuardarOperativa([FromBody] ConfiguracionOperativaDto dto)
    {
        if (dto.TopeConsumidorFinalSinDni < 0m)
            return BadRequest(new { mensaje = "El tope de Consumidor Final sin DNI no puede ser negativo." });

        await _repository.GuardarAsync(dto);
        return Ok(new { mensaje = "Configuración operativa guardada correctamente." });
    }
}
