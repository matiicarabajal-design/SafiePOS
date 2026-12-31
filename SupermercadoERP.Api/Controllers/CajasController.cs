using SupermercadoERP.Api.Services;
using System.Globalization;
using System.Text;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Configuracion;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
public class CajasController : ControllerBase
{
    private readonly ICajaRepository _repository;
    private readonly SupervisorTokenService _supervisorTokens;
    private readonly IConfiguracionOperativaRepository _configOperativa;
    private readonly AuditoriaService? _auditoria;

    public CajasController(
        ICajaRepository repository,
        SupervisorTokenService supervisorTokens,
        IConfiguracionOperativaRepository configOperativa,
        AuditoriaService? auditoria = null)
    {
        _repository = repository;
        _supervisorTokens = supervisorTokens;
        _configOperativa = configOperativa;
        _auditoria = auditoria;
    }

    private long? ObtenerUsuarioIdDesdeToken()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        return long.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet("abierta/{sucursalId:long}/{numeroCaja}")]
    public async Task<IActionResult> ObtenerAbierta(long sucursalId, short numeroCaja)
    {
        var caja = await _repository.ObtenerAbiertaAsync(sucursalId, numeroCaja);
        if (caja is null)
            return NotFound(new { mensaje = $"No hay caja abierta para la sucursal {sucursalId} y terminal #{numeroCaja}." });

        return Ok(caja);
    }

    [HttpGet("historial")]
    public async Task<IActionResult> ObtenerHistorial([FromQuery] int limite = 30)
    {
        var esSupervisorOAdmin = User.IsInRole("ADMIN") || User.IsInRole("SUPERVISOR");
        long? filtroUsuarioId = null;
        if (!esSupervisorOAdmin)
        {
            var usuarioId = ObtenerUsuarioIdDesdeToken();
            if (usuarioId is null)
                return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });
            filtroUsuarioId = usuarioId.Value;
        }

        var lista = await _repository.ObtenerHistorialAsync(limite, filtroUsuarioId);
        return Ok(lista);
    }

    [HttpPost("heartbeat")]
    public async Task<IActionResult> RegistrarHeartbeat([FromBody] HeartbeatTerminalRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        await _repository.RegistrarHeartbeatAsync(dto, usuarioId.Value, ip);
        return Ok(new { ok = true, servidorEn = DateTimeOffset.UtcNow });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("monitor")]
    public async Task<IActionResult> ObtenerMonitor([FromQuery] long sucursalId = 1)
    {
        var cfg = await _configOperativa.ObtenerAsync();
        var umbrales = new MonitorCajaThresholds(
            cfg.MonitorActivaSegundos,
            cfg.MonitorParadaMinutos,
            cfg.MonitorOfflineSegundos,
            cfg.MonitorTopeEfectivo);
        var lista = await _repository.ObtenerMonitorCajasAsync(sucursalId, umbrales);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN")]
    [HttpDelete("monitor/{sucursalId:long}/{numeroCaja}")]
    public async Task<IActionResult> DesactivarTerminalMonitor(long sucursalId, short numeroCaja)
    {
        var ok = await _repository.DesactivarTerminalMonitorAsync(sucursalId, numeroCaja);
        if (!ok)
            return NotFound(new { mensaje = $"No se encontró la terminal Caja #{numeroCaja} en el monitor." });
        return Ok(new { ok = true });
    }

    [HttpPost("abrir")]
    public async Task<IActionResult> Abrir([FromBody] AbrirCajaDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.MontoInicial < 0)
            return BadRequest("El monto inicial no puede ser negativo.");

        var existenteTerminal = await _repository.ObtenerAbiertaAsync(dto.SucursalId, dto.NumeroCaja);
        if (existenteTerminal is not null)
            return Conflict(new
            {
                mensaje = $"La terminal Caja #{dto.NumeroCaja} ya está abierta (sesión #{existenteTerminal.Id}, usuario #{existenteTerminal.UsuarioId}). Debe cerrarse antes de abrir un nuevo turno."
            });

        var existenteUsuario = await _repository.ObtenerAbiertaPorUsuarioAsync(usuarioId.Value);
        if (existenteUsuario is not null)
            return Conflict(new
            {
                mensaje = $"Ya tenés un turno abierto en la Caja #{existenteUsuario.NumeroCaja} (sesión #{existenteUsuario.Id}). Cerralo antes de abrir otra caja."
            });

        var dtoConUsuario = dto with { UsuarioId = usuarioId.Value };
        try
        {
            var id = await _repository.AbrirAsync(dtoConUsuario);
            return StatusCode(StatusCodes.Status201Created, new { id });
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == "23505")
        {
            var constraint = ex.ConstraintName ?? string.Empty;
            if (constraint.Contains("ux_cajas_terminal_abierta", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new
                {
                    mensaje = $"La terminal Caja #{dto.NumeroCaja} ya está abierta en la sucursal #{dto.SucursalId}. Debe cerrarse antes de abrir un nuevo turno."
                });
            }
            if (constraint.Contains("ux_cajas_usuario_abierta", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new
                {
                    mensaje = "Ya tenés un turno abierto en otra caja. Cerralo antes de abrir otra caja."
                });
            }
            return Conflict(new { mensaje = "Ya existe una caja abierta para esta terminal o usuario." });
        }
    }

    [HttpPost("{id:long}/cerrar")]
    public async Task<IActionResult> Cerrar(long id, [FromBody] CerrarCajaDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        if (dto.MontoCierre < 0)
            return BadRequest("El monto de cierre no puede ser negativo.");

        var caja = await _repository.ObtenerPorIdAsync(id);
        if (caja is null || !string.Equals(caja.Estado, "ABIERTA", StringComparison.OrdinalIgnoreCase))
            return NotFound(new { mensaje = $"No existe una caja abierta con ID {id}." });

        var esAdmin = User.IsInRole("ADMIN");
        if (!esAdmin && caja.UsuarioId != usuarioId.Value)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "Solo el cajero que abrió esta caja o un ADMIN puede cerrarla."
            });

        var resultado = await _repository.CerrarAsync(id, dto.MontoCierre);
        if (resultado is null)
            return NotFound(new { mensaje = $"No existe una caja abierta con ID {id}." });

        if (_auditoria is not null && resultado.Diferencia != 0m)
        {
            var uname = User.Identity?.Name ?? "CAJERO";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            var tipoDif = resultado.Diferencia < 0m ? "FALTANTE" : "SOBRANTE";
            await _auditoria.RegistrarAsync(
                usuarioId, uname, "DIFERENCIA_ARQUEO_CAJA", "CAJAS", id.ToString(),
                detalle: $"{tipoDif} de ${Math.Abs(resultado.Diferencia):N2} al cerrar Caja #{caja.NumeroCaja} (ID #{id}) | Esperado: ${resultado.MontoEsperado:N2}, Declarado: ${resultado.MontoCierre:N2}",
                terminalNombre: $"Caja #{caja.NumeroCaja}",
                ipOrigen: ip);
        }

        return Ok(resultado);
    }

    [HttpGet("{id:long}/arqueo")]
    public async Task<IActionResult> ObtenerArqueo(long id)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var caja = await _repository.ObtenerPorIdAsync(id);
        if (caja is null)
            return NotFound(new { mensaje = $"No existe una caja con ID {id}." });

        var esSupervisorOAdmin = User.IsInRole("ADMIN") || User.IsInRole("SUPERVISOR");
        if (!esSupervisorOAdmin && caja.UsuarioId != usuarioId.Value)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "Solo el cajero de esta caja o un ADMIN/SUPERVISOR puede consultar su arqueo."
            });

        if (!esSupervisorOAdmin && string.Equals(caja.Estado, "ABIERTA", StringComparison.OrdinalIgnoreCase))
        {
            var cfg = await _configOperativa.ObtenerAsync();
            if (cfg.ArqueoCiegoCajero)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    mensaje = "Arqueo ciego activo: cerrá el turno ingresando el efectivo contado para ver el resumen."
                });
            }
        }

        var arqueo = await _repository.ObtenerArqueoAsync(id);
        return arqueo is null ? NotFound() : Ok(arqueo);
    }

    [HttpGet("{id:long}/movimientos")]
    public async Task<IActionResult> ObtenerMovimientos(long id)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var caja = await _repository.ObtenerPorIdAsync(id);
        if (caja is null)
            return NotFound(new { mensaje = $"No existe una caja con ID {id}." });

        var esSupervisorOAdmin = User.IsInRole("ADMIN") || User.IsInRole("SUPERVISOR");
        if (!esSupervisorOAdmin && caja.UsuarioId != usuarioId.Value)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "Solo el cajero de esta caja o un ADMIN/SUPERVISOR puede consultar sus movimientos."
            });

        var movimientos = await _repository.ObtenerMovimientosAsync(id);
        return Ok(movimientos);
    }

    [HttpPost("{id:long}/movimientos")]
    public async Task<IActionResult> RegistrarMovimiento(long id, [FromBody] CrearMovimientoCajaRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var tipo = (dto.Tipo ?? string.Empty).Trim().ToUpperInvariant();
        var categoria = (dto.Categoria ?? string.Empty).Trim().ToUpperInvariant();
        var descripcion = (dto.Descripcion ?? string.Empty).Trim();

        if (tipo != "INGRESO" && tipo != "EGRESO")
            return BadRequest(new { mensaje = "Tipo inválido. Valores permitidos: INGRESO, EGRESO." });

        var categoriasValidas = tipo == "INGRESO"
            ? new[] { "REFUERZO", "OTRO" }
            : new[] { "RETIRO", "PROVEEDOR", "GASTO", "OTRO" };

        if (!categoriasValidas.Contains(categoria))
            return BadRequest(new { mensaje = $"Categoría '{categoria}' no válida para {tipo}. Permitidas: {string.Join(", ", categoriasValidas)}." });

        if (dto.Monto <= 0)
            return BadRequest(new { mensaje = "El monto debe ser mayor a cero." });

        if (string.IsNullOrWhiteSpace(descripcion))
            return BadRequest(new { mensaje = "La descripción es obligatoria." });

        if (descripcion.Length > 250)
            descripcion = descripcion[..250];

        var caja = await _repository.ObtenerPorIdAsync(id);
        if (caja is null)
            return NotFound(new { mensaje = $"No existe una caja con ID {id}." });

        var esAdmin = User.IsInRole("ADMIN");
        var esSupervisor = User.IsInRole("SUPERVISOR");
        if (!esAdmin && !esSupervisor && caja.UsuarioId != usuarioId.Value)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "Solo el cajero de esta caja o un ADMIN/SUPERVISOR puede registrar movimientos."
            });

        string? supervisorAutorizo = null;
        if (tipo == "EGRESO" && !esAdmin && !esSupervisor)
        {
            var supToken = Request.Headers["X-Supervisor-Token"].FirstOrDefault();
            if (!_supervisorTokens.ValidarYConsumir(supToken, usuarioId.Value, out supervisorAutorizo))
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    mensaje = "Los egresos de caja requieren autorización de supervisor."
                });
        }

        try
        {
            var movId = await _repository.RegistrarMovimientoAsync(new RegistrarMovimientoCajaDto(
                id,
                usuarioId.Value,
                tipo,
                categoria,
                dto.Monto,
                descripcion
            ));

            if (_auditoria is not null && tipo == "EGRESO")
            {
                var uname = User.Identity?.Name ?? "USUARIO";
                var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
                var supTxt = !string.IsNullOrWhiteSpace(supervisorAutorizo)
                    ? $" | Autorizado por supervisor '{supervisorAutorizo}'"
                    : "";
                await _auditoria.RegistrarAsync(
                    usuarioId, uname, "EGRESO_CAJA_MANUAL", "CAJAS", id.ToString(),
                    detalle: $"Egreso manual ({categoria}) de ${dto.Monto:N2} en Caja #{caja.NumeroCaja} por '{uname}'{supTxt} | Motivo: {descripcion}",
                    terminalNombre: $"Caja #{caja.NumeroCaja}",
                    ipOrigen: ip);
            }

            return StatusCode(StatusCodes.Status201Created, new { id = movId });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN")]
    [HttpGet("exportar-csv")]
    public async Task<IActionResult> ExportarCierresCsv(
        [FromQuery] string? desde = null,
        [FromQuery] string? hasta = null,
        [FromQuery] int limite = 200)
    {
        DateOnly? fechaDesde = null;
        DateOnly? fechaHasta = null;

        if (!string.IsNullOrWhiteSpace(desde))
        {
            if (!DateOnly.TryParse(desde, out var d))
                return BadRequest(new { mensaje = "Fecha 'desde' inválida. Usá YYYY-MM-DD." });
            fechaDesde = d;
        }

        if (!string.IsNullOrWhiteSpace(hasta))
        {
            if (!DateOnly.TryParse(hasta, out var h))
                return BadRequest(new { mensaje = "Fecha 'hasta' inválida. Usá YYYY-MM-DD." });
            fechaHasta = h;
        }

        var filas = await _repository.ObtenerCierresParaExportarAsync(fechaDesde, fechaHasta, limite);
        var sb = new StringBuilder();
        sb.AppendLine("caja_id;sucursal_id;terminal;cajero;estado;apertura;cierre;monto_inicial;ventas_efectivo;devoluciones_efectivo;cobros_cta_cte_efectivo;ingresos_manuales;egresos_manuales;esperado_efectivo;contado_cierre;diferencia;debito_neto;credito_neto;qr_neto;transferencia_neto;cta_cte_neto;total_ventas_neto");

        static string Esc(string s) => $"\"{s.Replace("\"", "\"\"")}\"";
        static string Num(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);

        foreach (var c in filas)
        {
            var apertura = c.AbiertaEn.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var cierre = c.CerradaEn.HasValue ? c.CerradaEn.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
            var contado = c.MontoCierre.HasValue ? Num(c.MontoCierre.Value) : "";
            var dif = c.Diferencia.HasValue ? Num(c.Diferencia.Value) : "";

            sb.AppendLine(string.Join(";",
                c.CajaId,
                c.SucursalId,
                c.NumeroCaja,
                Esc(c.Usuario),
                c.Estado,
                apertura,
                cierre,
                Num(c.MontoInicial),
                Num(c.VentasEfectivo),
                Num(c.DevolucionesEfectivo),
                Num(c.CobrosCuentaCorrienteEfectivo),
                Num(c.IngresosManuales),
                Num(c.EgresosManuales),
                Num(c.MontoEsperadoEfectivo),
                contado,
                dif,
                Num(c.DebitoNeto),
                Num(c.CreditoNeto),
                Num(c.QrNeto),
                Num(c.TransferenciaNeto),
                Num(c.CuentaCorrienteNeto),
                Num(c.TotalVentasNeto)));
        }

        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, bytes, 0, bom.Length);
        Buffer.BlockCopy(body, 0, bytes, bom.Length, body.Length);

        var nombre = $"cierres_caja_{DateTime.Now:yyyyMMdd_HHmm}.csv";
        return File(bytes, "text/csv; charset=utf-8", nombre);
    }
}
