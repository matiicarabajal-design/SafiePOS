using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/mercadopago")]
[Authorize]
public class MercadoPagoController : ControllerBase
{
    private readonly MercadoPagoService _service;

    public MercadoPagoController(MercadoPagoService service)
    {
        _service = service;
    }

    public record CrearOrdenQrRequest(decimal Monto, string? Titulo = null, string? ExternalPosId = null);

    [HttpGet("config")]
    [Authorize(Roles = "ADMIN")]
    public async Task<ActionResult<ConfigMercadoPagoDto>> ObtenerConfig()
        => Ok(await _service.ObtenerConfigAsync());

    [HttpPut("config")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> GuardarConfig([FromBody] GuardarConfigMercadoPagoRequest req)
    {
        await _service.GuardarConfigAsync(req);
        return Ok(new { mensaje = "Configuración de Mercado Pago guardada." });
    }

    [HttpPost("orden-qr")]
    public async Task<ActionResult<OrdenQrMercadoPagoResultado>> CrearOrdenQr(
        [FromBody] CrearOrdenQrRequest req, CancellationToken ct)
    {
        var res = await _service.CrearOrdenQrAsync(req.Monto, req.Titulo, ct, req.ExternalPosId);
        return Ok(res);
    }

    [HttpGet("orden-qr/{externalReference}/estado")]
    public async Task<ActionResult<OrdenQrMercadoPagoResultado>> ConsultarEstado(
        string externalReference, CancellationToken ct)
    {
        var res = await _service.ConsultarEstadoOrdenAsync(externalReference, ct);
        return Ok(res);
    }
}
