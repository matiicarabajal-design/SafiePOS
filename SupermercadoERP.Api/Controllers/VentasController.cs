using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Ventas;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
public class VentasController : ControllerBase
{
    private readonly IVentaRepository _repository;
    private readonly AfipService _afip;
    private readonly SupervisorTokenService _supervisorTokens;
    private readonly AuditoriaService? _auditoria;
    private readonly FiscalContingenciaService? _contingencia;
    private readonly SupermercadoERP.Application.Configuracion.IConfiguracionOperativaRepository? _configOperativa;

    public VentasController(
        IVentaRepository repository,
        AfipService afip,
        SupervisorTokenService supervisorTokens,
        AuditoriaService? auditoria = null,
        FiscalContingenciaService? contingencia = null,
        SupermercadoERP.Application.Configuracion.IConfiguracionOperativaRepository? configOperativa = null)
    {
        _repository = repository;
        _afip = afip;
        _supervisorTokens = supervisorTokens;
        _auditoria = auditoria;
        _contingencia = contingencia;
        _configOperativa = configOperativa;
    }

    private long? ObtenerUsuarioIdDesdeToken()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> ObtenerRecientes([FromQuery] int limite = 50)
    {
        var ventas = await _repository.ObtenerRecientesAsync(limite);
        return Ok(ventas);
    }

    [HttpGet("buscar")]
    public async Task<IActionResult> Buscar(
        [FromQuery] string? q = null,
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null,
        [FromQuery] string? estado = null,
        [FromQuery] short? medioPagoId = null,
        [FromQuery] long? clienteId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        DateOnly? fDesde = null;
        if (!string.IsNullOrWhiteSpace(desde))
        {
            if (!DateOnly.TryParse(desde, out var d))
                return BadRequest(new { mensaje = "Fecha 'desde' inválida. Usá YYYY-MM-DD." });
            fDesde = d;
        }

        DateOnly? fHasta = null;
        if (!string.IsNullOrWhiteSpace(hasta))
        {
            if (!DateOnly.TryParse(hasta, out var h))
                return BadRequest(new { mensaje = "Fecha 'hasta' inválida. Usá YYYY-MM-DD." });
            fHasta = h;
        }

        var resultado = await _repository.BuscarAsync(new BuscarVentasFiltroDto(
            q, fDesde, fHasta, estado, medioPagoId, clienteId, page, pageSize));
        return Ok(resultado);
    }

    [HttpPost]
    public async Task<IActionResult> RegistrarVenta([FromBody] RegistrarVentaDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.Items.Count == 0)
            return BadRequest(new { mensaje = "La venta debe tener al menos un producto." });

        if (dto.Items.Any(i => i.Cantidad <= 0 || i.Descuento < 0))
            return BadRequest(new { mensaje = "Todos los ítems deben tener cantidad > 0 y descuento >= 0." });

        if (dto.Descuento < 0)
            return BadRequest(new { mensaje = "El descuento general no puede ser negativo." });

        if (dto.Pagos.Count == 0 || dto.Pagos.Any(p => p.Monto <= 0))
            return BadRequest(new { mensaje = "Todos los pagos deben tener un monto mayor a cero." });

        var montoFiado = dto.Pagos.Where(p => p.MedioPagoId == 6).Sum(p => p.Monto);
        if (montoFiado > 0 && (!dto.ClienteId.HasValue || dto.ClienteId <= 0))
            return BadRequest(new { mensaje = "Seleccioná un cliente para registrar una venta en Cuenta Corriente." });

        string? supervisorAutorizo = null;
        var esSupervisorOAdmin = User.IsInRole("ADMIN") || User.IsInRole("SUPERVISOR");
        Func<bool>? autorizarDescuentoAlto = esSupervisorOAdmin
            ? null
            : () =>
            {
                var supToken = Request.Headers["X-Supervisor-Token"].FirstOrDefault();
                return _supervisorTokens.ValidarYConsumir(supToken, usuarioId.Value, out supervisorAutorizo);
            };

        var dtoConUsuario = dto with { UsuarioId = usuarioId.Value };
        try
        {
            var resultado = await _repository.RegistrarVentaAsync(dtoConUsuario, autorizarDescuentoAlto);

            // Antifraude: registrar si la venta aplicó un descuento significativo (> 10%)
            if (_auditoria is not null)
            {
                var descItems = dto.Items.Sum(i => i.Descuento);
                var descTotal = dto.Descuento + descItems;
                var brutoEstimado = resultado.Total + descTotal;
                var pctTotal = brutoEstimado > 0m ? (descTotal / brutoEstimado) * 100m : 0m;
                if (pctTotal > 10m)
                {
                    var uname = User.Identity?.Name ?? "POS";
                    var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                    var autorizoTxt = !string.IsNullOrWhiteSpace(supervisorAutorizo)
                        ? $" | Autorizado por supervisor '{supervisorAutorizo}'"
                        : (esSupervisorOAdmin ? $" | Aplicado directamente por {uname}" : "");
                    await _auditoria.RegistrarAsync(
                        usuarioId, uname, "DESCUENTO_ALTO_VENTA", "VENTAS", resultado.Id.ToString(),
                        detalle: $"Venta #{resultado.Id} con descuento ${descTotal:N2} ({pctTotal:0.#}%) sobre ${brutoEstimado:N2} -> Total ${resultado.Total:N2}{autorizoTxt}",
                        terminalNombre: $"Caja ID #{dto.CajaId}",
                        ipOrigen: ip);
                }
            }

            return StatusCode(StatusCodes.Status201Created, new
            {
                id = resultado.Id,
                subtotal = resultado.Subtotal,
                total = resultado.Total,
                vuelto = resultado.Vuelto
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { mensaje = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { mensaje = ex.Message });
        }
    }

    [HttpGet("por-idempotency-key/{key:guid}")]
    public async Task<IActionResult> ObtenerPorIdempotencyKey(Guid key)
    {
        var venta = await _repository.ObtenerPorIdempotencyKeyAsync(key);
        if (venta is null)
            return NotFound(new { existe = false, mensaje = "No existe una venta registrada con esa clave de idempotencia." });

        return Ok(new
        {
            id = venta.Id,
            subtotal = venta.Subtotal,
            total = venta.Total,
            vuelto = venta.Vuelto
        });
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> ObtenerPorId(long id)
    {
        var venta = await _repository.ObtenerPorIdAsync(id);
        if (venta is null)
            return NotFound(new { mensaje = $"No existe una venta con ID {id}." });

        return Ok(venta);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("{id:long}/anular")]
    public async Task<IActionResult> Anular(long id, [FromBody] AnularVentaRequestDto? dto = null)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var anulada = await _repository.AnularVentaAsync(
                id, usuarioId.Value, dto?.Motivo, dto?.CajaId, dto?.ResolucionFiadoPagado,
                dto?.ConfirmarImpactoCajaAjena ?? false);
            if (!anulada)
                return NotFound(new { mensaje = $"No existe una venta completada con ID {id} (o ya está anulada)." });

            if (_contingencia is not null)
                await _contingencia.CancelarFacturaPendientePorAnulacionAsync(id, HttpContext.RequestAborted);

            var contracargos = await _repository.ObtenerContracargosAsync("PENDIENTE", id);

            if (_auditoria is not null)
            {
                var uname = User.Identity?.Name ?? "SUPERVISOR";
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                var resTxt = string.IsNullOrWhiteSpace(dto?.ResolucionFiadoPagado) ? "" : $" | Fiado: {dto.ResolucionFiadoPagado}";
                var ajenaTxt = dto?.ConfirmarImpactoCajaAjena == true ? " | Confirmó impacto en caja abierta ajena" : "";
                var contraTxt = contracargos.Count > 0 ? $" | {contracargos.Count} contracargo(s) electrónico(s) pendiente(s)" : "";
                await _auditoria.RegistrarAsync(
                    usuarioId, uname, "ANULAR_VENTA", "VENTAS", id.ToString(),
                    detalle: $"'{uname}' anuló Venta #{id} | Motivo: {dto?.Motivo ?? "(sin motivo)"}{resTxt}{ajenaTxt}{contraTxt}",
                    terminalNombre: dto?.CajaId.HasValue == true ? $"Caja ID #{dto.CajaId.Value}" : null,
                    ipOrigen: ip);
            }

            ResultadoComprobanteFiscal? nc = null;
            string? advertenciaFiscal = null;
            try
            {
                nc = await _afip.EmitirNotaCreditoSiCorrespondeAsync(id, null, HttpContext.RequestAborted);
                if (nc is not null && _contingencia is not null)
                    await _contingencia.MarcarNotaCreditoEmitidaAsync(id, null, HttpContext.RequestAborted);
            }
            catch (AfipRechazoException exFiscal)
            {
                advertenciaFiscal = $"Venta anulada, pero ARCA rechazó la Nota de Crédito automática: {exFiscal.Message}";
            }
            catch (Exception exFiscal)
            {
                if (_contingencia is not null)
                    await _contingencia.EncolarNotaCreditoAsync(id, null, null, exFiscal.Message, HttpContext.RequestAborted);
                advertenciaFiscal = $"Venta anulada, pero falló la Nota de Crédito automática (encolada en Contingencia ARCA): {exFiscal.Message}";
            }

            if (nc is not null || advertenciaFiscal is not null || contracargos.Count > 0)
            {
                return Ok(new
                {
                    anulada = true,
                    notaCredito = nc,
                    advertenciaFiscal,
                    contracargosPendientes = contracargos
                });
            }

            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { mensaje = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { mensaje = ex.Message });
        }
    }

    [HttpGet("{id:long}/devoluciones")]
    public async Task<IActionResult> ObtenerDevoluciones(long id)
    {
        var lista = await _repository.ObtenerDevolucionesPorVentaAsync(id);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("{id:long}/devoluciones")]
    public async Task<IActionResult> RegistrarDevolucion(long id, [FromBody] RegistrarDevolucionDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var dtoFinal = dto with { VentaId = id, UsuarioId = usuarioId.Value };
        try
        {
            var res = await _repository.RegistrarDevolucionAsync(dtoFinal);

            if (_auditoria is not null)
            {
                var uname = User.Identity?.Name ?? "SUPERVISOR";
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                await _auditoria.RegistrarAsync(
                    usuarioId, uname, "DEVOLUCION_VENTA", "VENTAS", id.ToString(),
                    detalle: $"'{uname}' registró devolución #{res.Id} sobre Venta #{id} por ${res.TotalReintegrado:N2} (Cta.Cte.: ${res.MontoDescontadoCuentaCorriente:N2}, Medio: ${res.MontoReintegradoMedio:N2}) | Motivo: {dto.Motivo}",
                    terminalNombre: dto.CajaId.HasValue ? $"Caja ID #{dto.CajaId.Value}" : null,
                    ipOrigen: ip);
            }
            ResultadoComprobanteFiscal? nc = null;
            string? advertenciaFiscal = null;

            if (res.TotalReintegrado > 0m)
            {
                try
                {
                    nc = await _afip.EmitirNotaCreditoSiCorrespondeAsync(
                        id, res.Id, HttpContext.RequestAborted, res.TotalReintegrado);
                    if (nc is not null && _contingencia is not null)
                        await _contingencia.MarcarNotaCreditoEmitidaAsync(id, res.Id, HttpContext.RequestAborted);
                }
                catch (AfipRechazoException exFiscal)
                {
                    advertenciaFiscal = $"Devolución registrada, pero ARCA rechazó la Nota de Crédito parcial: {exFiscal.Message}";
                }
                catch (Exception exFiscal)
                {
                    if (_contingencia is not null)
                        await _contingencia.EncolarNotaCreditoAsync(id, res.Id, res.TotalReintegrado, exFiscal.Message, HttpContext.RequestAborted);
                    advertenciaFiscal = $"Devolución registrada, pero falló la Nota de Crédito parcial automática (encolada en Contingencia ARCA): {exFiscal.Message}";
                }
            }

            return StatusCode(StatusCodes.Status201Created, new
            {
                id = res.Id,
                ventaId = res.VentaId,
                totalReintegrado = res.TotalReintegrado,
                montoDescontadoCuentaCorriente = res.MontoDescontadoCuentaCorriente,
                montoReintegradoMedio = res.MontoReintegradoMedio,
                notaCredito = nc,
                advertenciaFiscal
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { mensaje = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("contracargos")]
    public async Task<IActionResult> ObtenerContracargos([FromQuery] string? estado = null, [FromQuery] long? ventaId = null)
    {
        var lista = await _repository.ObtenerContracargosAsync(estado, ventaId);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("contracargos/{contracargoId:long}/resolver")]
    public async Task<IActionResult> ResolverContracargo(long contracargoId, [FromBody] ResolverContracargoRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var ok = await _repository.ResolverContracargoAsync(contracargoId, usuarioId.Value, dto.ReferenciaReversa, dto.Observaciones);
            if (!ok)
                return NotFound(new { mensaje = $"No existe un contracargo pendiente con ID {contracargoId}." });

            if (_auditoria is not null)
            {
                var uname = User.Identity?.Name ?? "SUPERVISOR";
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                await _auditoria.RegistrarAsync(
                    usuarioId, uname, "RESOLVER_CONTRACARGO", "VENTAS", contracargoId.ToString(),
                    detalle: $"'{uname}' marcó como resuelto el contracargo #{contracargoId} | Ref. reversa: {dto.ReferenciaReversa}",
                    ipOrigen: ip);
            }

            return Ok(new { resuelto = true, mensaje = $"Contracargo #{contracargoId} marcado como resuelto." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [HttpPost("sincronizar-offline")]
    public async Task<IActionResult> SincronizarOffline([FromBody] SupermercadoERP.Application.Offline.SincronizarVentaOfflineRequestDto req)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var reqAuth = req with { Venta = req.Venta with { UsuarioId = usuarioId.Value } };
            var res = await _repository.SincronizarVentaOfflineAsync(reqAuth);

            // Si sincronizó una venta nueva y el comercio tiene facturación automática, encolar en contingencia ARCA
            if (res.Estado == "SINCRONIZADA" && res.VentaId.HasValue && _contingencia is not null && _configOperativa is not null)
            {
                try
                {
                    var cfgOp = await _configOperativa.ObtenerAsync();
                    if (cfgOp.FacturarAutomaticoAlCobrar)
                    {
                        await _contingencia.EncolarAsync(res.VentaId.Value, "Venta sincronizada desde modo offline");
                    }
                }
                catch
                {
                    // No frenar la sincronización de ventas por un fallo temporal al encolar contingencia fiscal
                }
            }

            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("conflictos-offline")]
    public async Task<IActionResult> ObtenerConflictosOffline([FromQuery] string? estado = null)
    {
        var lista = await _repository.ListarConflictosOfflineAsync(estado);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("conflictos-offline/{conflictoId:long}/resolver")]
    public async Task<IActionResult> ResolverConflictoOffline(
        long conflictoId,
        [FromBody] SupermercadoERP.Application.Offline.ResolverConflictoOfflineRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var ok = await _repository.ResolverConflictoOfflineAsync(conflictoId, usuarioId.Value, dto.Accion, dto.Observacion);
            if (!ok) return NotFound(new { mensaje = $"Conflicto offline #{conflictoId} no encontrado o ya resuelto." });
            return Ok(new { resuelto = true, mensaje = $"Conflicto offline #{conflictoId} marcado como {dto.Accion}." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }
}
