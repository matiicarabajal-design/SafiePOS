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

        if (!PoliticasAnulacionFiado.EsValida(dto.PoliticaAnulacionFiadoPagado))
            return BadRequest(new { mensaje = "Política de anulación de fiado inválida. Valores permitidos: ELEGIBLE, SALDO_A_FAVOR, DEVOLVER_EFECTIVO, SOLO_DEVOLUCIONES." });

        if (dto.MonitorActivaSegundos is < 10 or > 300)
            return BadRequest(new { mensaje = "El umbral de caja activa debe estar entre 10 y 300 segundos." });

        if (dto.MonitorParadaMinutos is < 1 or > 60)
            return BadRequest(new { mensaje = "El umbral de caja parada debe estar entre 1 y 60 minutos." });

        if (dto.MonitorOfflineSegundos is < 15 or > 300)
            return BadRequest(new { mensaje = "El umbral sin conexión debe estar entre 15 y 300 segundos." });

        if (dto.MonitorTopeEfectivo < 0m)
            return BadRequest(new { mensaje = "El tope de efectivo en cajón no puede ser negativo." });

        await _repository.GuardarAsync(dto);
        return Ok(new { mensaje = "Configuración operativa guardada correctamente." });
    }
}
