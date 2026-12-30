using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Mantenimiento;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class HealthController : ControllerBase
{
    private readonly ISistemaRepository _sistema;

    public HealthController(ISistemaRepository sistema)
    {
        _sistema = sistema;
    }

    [HttpGet]
    public async Task<IActionResult> Check()
    {
        try
        {
            var result = await _sistema.PingAsync();
            return Ok(new { status = "OK", database = "connected", result });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { status = "ERROR", message = ex.Message });
        }
    }
}
