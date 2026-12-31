using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Fiscal;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/fiscal")]
[Authorize]
public class FiscalController : ControllerBase
{
    private readonly IFiscalRepository _repository;
    private readonly AfipService _afip;
    private readonly FiscalContingenciaService _contingencia;
    private readonly SecretProtector _secrets;

    public FiscalController(
        IFiscalRepository repository,
        AfipService afip,
        FiscalContingenciaService contingencia,
        SecretProtector secrets)
    {
        _repository = repository;
        _afip = afip;
        _contingencia = contingencia;
        _secrets = secrets;
    }

    [HttpGet("config")]
    public async Task<ActionResult<ConfiguracionFiscalDto>> GetConfig()
    {
        var cfg = await _repository.ObtenerConfigAsync();
        if (cfg is null) return NotFound();

        return Ok(new ConfiguracionFiscalDto(
            cfg.RazonSocial, cfg.Cuit, cfg.CondicionIva, cfg.PuntoVenta,
            cfg.IngresosBrutos, cfg.InicioActividades, cfg.DomicilioComercial,
            cfg.ModoAfip, cfg.CertificadoPfxPath, cfg.TienePasswordCertificado));
    }

    public record ActualizarConfigFiscalRequest(
        string RazonSocial, string Cuit, string CondicionIva, int PuntoVenta,
        string? IngresosBrutos, DateOnly? InicioActividades, string? DomicilioComercial,
        string ModoAfip, string? CertificadoPfxPath, string? CertificadoPassword);

    [HttpPut("config")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> PutConfig([FromBody] ActualizarConfigFiscalRequest req)
    {
        var pwdProtegida = string.IsNullOrWhiteSpace(req.CertificadoPassword)
            ? null
            : _secrets.Protect(req.CertificadoPassword);

        await _repository.ActualizarConfigAsync(new ActualizarConfigFiscalDto(
            req.RazonSocial, req.Cuit, req.CondicionIva, req.PuntoVenta,
            req.IngresosBrutos, req.InicioActividades, req.DomicilioComercial,
            req.ModoAfip, req.CertificadoPfxPath, pwdProtegida));

        return Ok(new { mensaje = "Configuración fiscal actualizada." });
    }

    [HttpPost("probar-conexion")]
    [Authorize(Roles = "ADMIN")]
    public async Task<ActionResult<DiagnosticoArcaResultado>> ProbarConexionArca(CancellationToken ct)
    {
        var res = await _afip.ProbarConfiguracionArcaAsync(ct);
        return Ok(res);
    }

    [HttpPost("ventas/{ventaId:long}/emitir")]
    public async Task<ActionResult<ResultadoComprobanteFiscal>> EmitirFactura(long ventaId, CancellationToken ct)
    {
        try
        {
            var res = await _afip.EmitirFacturaVentaAsync(ventaId, ct);
            await _contingencia.MarcarEmitidoAsync(ventaId, ct);
            return Ok(res);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { mensaje = ex.Message }); }
        catch (AfipRechazoException ex)
        {
            return BadRequest(new { encolado = false, mensaje = ex.Message });
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("normativa ARCA", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("CUIT del emisor", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("configuración fiscal", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("certificado .pfx", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { encolado = false, mensaje = ex.Message });
        }
        catch (Exception ex)
        {
            await _contingencia.EncolarAsync(ventaId, ex.Message, ct);
            return BadRequest(new { encolado = true, mensaje = $"Venta #{ventaId} encolada en contingencia ARCA: {ex.Message}" });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("ventas/{ventaId:long}/nota-credito")]
    public async Task<ActionResult<ResultadoComprobanteFiscal>> EmitirNotaCredito(long ventaId, CancellationToken ct)
    {
        try
        {
            var res = await _afip.EmitirNotaCreditoVentaAsync(ventaId, null, ct);
            await _contingencia.MarcarNotaCreditoEmitidaAsync(ventaId, null, ct);
            return Ok(res);
        }
        catch (AfipRechazoException ex)
        {
            return BadRequest(new { encolado = false, mensaje = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("ventas/{ventaId:long}/devoluciones/{devolucionId:long}/nota-credito")]
    public async Task<ActionResult<ResultadoComprobanteFiscal>> EmitirNotaCreditoDevolucion(long ventaId, long devolucionId, CancellationToken ct)
    {
        try
        {
            var res = await _afip.EmitirNotaCreditoVentaAsync(ventaId, devolucionId, ct);
            await _contingencia.MarcarNotaCreditoEmitidaAsync(ventaId, devolucionId, ct);
            return Ok(res);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { mensaje = ex.Message }); }
        catch (AfipRechazoException ex)
        {
            return BadRequest(new { encolado = false, mensaje = ex.Message });
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("no tiene una factura fiscal aprobada", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("CUIT del emisor", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("configuración fiscal", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("certificado .pfx", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { encolado = false, mensaje = ex.Message });
        }
        catch (Exception ex)
        {
            await _contingencia.EncolarNotaCreditoAsync(ventaId, devolucionId, null, ex.Message, ct);
            return BadRequest(new { encolado = true, mensaje = $"Nota de Crédito por devolución #{devolucionId} encolada en contingencia ARCA: {ex.Message}" });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("comprobantes")]
    public async Task<IActionResult> ListarComprobantes([FromQuery] int limite = 50)
    {
        var lista = await _repository.ListarComprobantesAsync(limite);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("contingencia")]
    public async Task<IActionResult> ListarContingencia([FromQuery] int limite = 50, CancellationToken ct = default)
    {
        var lista = await _contingencia.ListarAsync(limite, ct);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("contingencia/reintentar")]
    public async Task<IActionResult> ReintentarContingencia(CancellationToken ct = default)
    {
        var (emitidos, pendientes) = await _contingencia.ProcesarPendientesAsync(ct);
        return Ok(new { emitidos, pendientes, mensaje = $"Reintento finalizado: {emitidos} emitidos, {pendientes} pendientes." });
    }
}
