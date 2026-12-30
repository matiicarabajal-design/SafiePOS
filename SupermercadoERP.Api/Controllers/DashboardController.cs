using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Dashboard;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
[Authorize(Roles = "ADMIN")]
public class DashboardController : ControllerBase
{
    private readonly IDashboardRepository _repository;

    public DashboardController(IDashboardRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("resumen")]
    public async Task<IActionResult> ObtenerResumen([FromQuery] long sucursalId = 1)
    {
        var resumen = await _repository.ObtenerResumenAsync(sucursalId);
        return Ok(resumen);
    }
}
