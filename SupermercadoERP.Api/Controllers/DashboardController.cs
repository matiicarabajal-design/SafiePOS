using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Dashboard;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
[Authorize(Roles = "ADMIN,SUPERVISOR")]
public class DashboardController : ControllerBase
{
    private readonly IDashboardRepository _repository;

    public DashboardController(IDashboardRepository repository)
    {
        _repository = repository;
    }

    [HttpGet("resumen")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ObtenerResumen([FromQuery] long sucursalId = 1)
    {
        var resumen = await _repository.ObtenerResumenAsync(sucursalId);
        return Ok(resumen);
    }

    /// <summary>
    /// Resumen operativo de piso para SUPERVISOR y ADMIN (cajas abiertas, stock bajo,
    /// vencimientos y contracargos pendientes — sin métricas gerenciales/financieras sensibles).
    /// </summary>
    [HttpGet("resumen-operativo")]
    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    public async Task<IActionResult> ObtenerResumenOperativo([FromQuery] long sucursalId = 1)
    {
        var resumen = await _repository.ObtenerResumenOperativoAsync(sucursalId);
        return Ok(resumen);
    }
}
