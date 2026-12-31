using System.Globalization;
using System.Text;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Productos;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
public class ProductosController : ControllerBase
{
    private readonly IProductoRepository _repository;
    private readonly ICodigoAlternativoRepository _codigosAlt;
    private readonly AuditoriaService? _auditoria;

    public ProductosController(
        IProductoRepository repository,
        ICodigoAlternativoRepository codigosAlt,
        AuditoriaService? auditoria = null)
    {
        _repository = repository;
        _codigosAlt = codigosAlt;
        _auditoria = auditoria;
    }

    private long? ObtenerUsuarioIdDesdeToken()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        return long.TryParse(raw, out var id) ? id : null;
    }

    private static string? ValidarAjuste(AjustePreciosRequestDto dto)
    {
        var alcance = (dto.Alcance ?? "").Trim().ToUpperInvariant();
        if (alcance != "TODOS" && alcance != "CATEGORIA" && alcance != "PROVEEDOR" && alcance != "MARCA")
            return "Alcance inválido. Valores permitidos: TODOS, CATEGORIA, PROVEEDOR, MARCA.";

        if (alcance == "CATEGORIA" && (!dto.CategoriaId.HasValue || dto.CategoriaId <= 0))
            return "Seleccioná una categoría válida.";

        if (alcance == "PROVEEDOR" && (!dto.ProveedorId.HasValue || dto.ProveedorId <= 0))
            return "Seleccioná un proveedor válido.";

        if (alcance == "MARCA" && string.IsNullOrWhiteSpace(dto.Marca))
            return "Ingresá una marca válida.";

        if (dto.Porcentaje == 0 || dto.Porcentaje <= -100 || dto.Porcentaje > 1000)
            return "El porcentaje debe ser distinto de 0, mayor a -100 y menor o igual a 1000.";

        if (dto.Redondeo < 0)
            return "El redondeo no puede ser negativo.";

        return null;
    }

    [HttpGet]
    public async Task<IActionResult> ObtenerTodos()
    {
        var productos = await _repository.ObtenerTodosAsync();
        return Ok(productos);
    }

    [HttpGet("buscar")]
    public async Task<IActionResult> BuscarPaginado(
        [FromQuery] string? q = null,
        [FromQuery] long? categoriaId = null,
        [FromQuery] bool soloActivos = true,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var res = await _repository.BuscarPaginadoAsync(q, categoriaId, soloActivos, page, pageSize);
        return Ok(res);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("precios-modificados")]
    public async Task<IActionResult> ObtenerConPrecioModificado(
        [FromQuery] DateTimeOffset? desde = null,
        [FromQuery] int horas = 24,
        [FromQuery] int limite = 500)
    {
        var horasNorm = Math.Clamp(horas, 1, 24 * 90);
        var corteUtc = desde?.ToUniversalTime() ?? DateTimeOffset.UtcNow.AddHours(-horasNorm);
        var lista = await _repository.ObtenerConPrecioModificadoAsync(corteUtc, limite);
        return Ok(lista);
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> ObtenerPorId(long id)
    {
        var producto = await _repository.ObtenerPorIdAsync(id);
        if (producto is null)
            return NotFound(new { mensaje = $"No existe un producto con ID {id}." });

        return Ok(producto);
    }

    [HttpGet("codigo/{codigoBarras}")]
    public async Task<IActionResult> ObtenerPorCodigoBarras(string codigoBarras)
    {
        var producto = await _repository.ObtenerPorCodigoBarrasAsync(codigoBarras);
        if (producto is null)
            return NotFound(new { mensaje = $"No existe un producto con código de barras {codigoBarras}." });

        return Ok(producto);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearProductoDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.CodigoBarras) || string.IsNullOrWhiteSpace(dto.Descripcion))
            return BadRequest("Código de barras y descripción son obligatorios.");

        if (dto.PrecioVenta <= 0)
            return BadRequest("El precio de venta debe ser mayor a cero.");

        if (dto.StockMinimo < 0)
            return BadRequest("El stock mínimo no puede ser negativo.");

        var id = await _repository.CrearAsync(dto);
        return CreatedAtAction(nameof(ObtenerTodos), new { id }, new { id });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Actualizar(long id, [FromBody] ActualizarProductoDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.CodigoBarras) || string.IsNullOrWhiteSpace(dto.Descripcion))
            return BadRequest("Código de barras y descripción son obligatorios.");

        if (dto.PrecioVenta <= 0)
            return BadRequest("El precio de venta debe ser mayor a cero.");

        if (dto.StockMinimo < 0)
            return BadRequest("El stock mínimo no puede ser negativo.");

        var anterior = await _repository.ObtenerPorIdAsync(id);
        var actualizado = await _repository.ActualizarAsync(id, dto);
        if (!actualizado)
            return NotFound(new { mensaje = $"No existe un producto con ID {id}." });

        if (_auditoria is not null && anterior is not null && dto.PrecioVenta < anterior.PrecioVenta)
        {
            var uid = ObtenerUsuarioIdDesdeToken();
            var uname = User.Identity?.Name ?? "SUPERVISOR";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            var pctBaja = anterior.PrecioVenta > 0m
                ? ((anterior.PrecioVenta - dto.PrecioVenta) / anterior.PrecioVenta) * 100m
                : 0m;
            await _auditoria.RegistrarAsync(
                uid, uname, "BAJA_PRECIO_PRODUCTO", "PRODUCTOS", id.ToString(),
                detalle: $"'{uname}' bajó precio de '{anterior.Descripcion}' de ${anterior.PrecioVenta:N2} a ${dto.PrecioVenta:N2} (-{pctBaja:0.#}%)",
                ipOrigen: ip);
        }

        return NoContent();
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPut("{id:long}/stock-minimo")]
    public async Task<IActionResult> ActualizarStockMinimo(long id, [FromBody] ActualizarStockMinimoDto dto)
    {
        if (dto.StockMinimo < 0)
            return BadRequest(new { mensaje = "El stock mínimo no puede ser negativo." });

        var actualizado = await _repository.ActualizarStockMinimoAsync(id, dto.StockMinimo);
        if (!actualizado)
            return NotFound(new { mensaje = $"No existe un producto con ID {id}." });

        return NoContent();
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Eliminar(long id)
    {
        var eliminado = await _repository.EliminarAsync(id);
        if (!eliminado)
            return NotFound(new { mensaje = $"No existe un producto con ID {id}." });

        if (_auditoria is not null)
        {
            var uid = ObtenerUsuarioIdDesdeToken();
            var uname = User.Identity?.Name ?? "SUPERVISOR";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            await _auditoria.RegistrarAsync(
                uid, uname, "BAJA_PRODUCTO", "PRODUCTOS", id.ToString(),
                detalle: $"'{uname}' desactivó Producto #{id}",
                ipOrigen: ip);
        }

        return NoContent();
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("ajustar-precios/preview")]
    public async Task<IActionResult> PreviewAjustePrecios([FromBody] AjustePreciosRequestDto dto)
    {
        var error = ValidarAjuste(dto);
        if (error is not null)
            return BadRequest(new { mensaje = error });

        var preview = await _repository.PreviewAjustePreciosAsync(dto);
        return Ok(preview);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("ajustar-precios")]
    public async Task<IActionResult> AjustarPrecios([FromBody] AjustePreciosRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        var error = ValidarAjuste(dto);
        if (error is not null)
            return BadRequest(new { mensaje = error });

        try
        {
            var resultado = await _repository.AjustarPreciosAsync(usuarioId.Value, dto);
            return Ok(resultado);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("ajustar-precios/{historialId:long}/revertir")]
    public async Task<IActionResult> RevertirAjustePrecios(long historialId)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var resultado = await _repository.RevertirAjustePreciosAsync(historialId, usuarioId.Value);
            return Ok(resultado);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("ajustar-precios/historial")]
    public async Task<IActionResult> ObtenerHistorialAjustes([FromQuery] int limite = 30)
    {
        var historial = await _repository.ObtenerHistorialAjustesAsync(limite);
        return Ok(historial);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpGet("exportar-csv")]
    public async Task<IActionResult> ExportarCsv([FromQuery] long sucursalId = 1)
    {
        var filas = await _repository.ObtenerParaExportarCsvAsync(sucursalId);
        var sb = new StringBuilder();
        sb.AppendLine("codigo_barras;descripcion;categoria;unidad_medida;precio_costo;precio_venta;iva_porcentaje;stock_minimo;stock_actual;activo");

        static string Esc(string s) => $"\"{s.Replace("\"", "\"\"")}\"";
        static string Num(decimal d, string fmt) => d.ToString(fmt, CultureInfo.InvariantCulture);

        foreach (var p in filas)
        {
            sb.AppendLine(string.Join(";",
                Esc(p.CodigoBarras),
                Esc(p.Descripcion),
                Esc(p.Categoria),
                p.UnidadMedida,
                Num(p.PrecioCosto, "0.00"),
                Num(p.PrecioVenta, "0.00"),
                Num(p.IvaPorcentaje, "0.00"),
                Num(p.StockMinimo, "0.###"),
                Num(p.StockActual, "0.###"),
                p.Activo ? "SI" : "NO"));
        }

        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, bytes, 0, bom.Length);
        Buffer.BlockCopy(body, 0, bytes, bom.Length, body.Length);

        var nombre = $"productos_{DateTime.Now:yyyyMMdd_HHmm}.csv";
        return File(bytes, "text/csv; charset=utf-8", nombre);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("importar-csv/preview")]
    public async Task<IActionResult> PreviewImportarCsv([FromBody] ImportarProductosCsvRequestDto dto)
    {
        try
        {
            var res = await _repository.PreviewImportarCsvAsync(dto);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("importar-csv")]
    public async Task<IActionResult> ImportarCsv([FromBody] ImportarProductosCsvRequestDto dto)
    {
        var usuarioId = ObtenerUsuarioIdDesdeToken();
        if (usuarioId is null)
            return Unauthorized(new { mensaje = "Token inválido: no contiene usuarioId." });

        try
        {
            var res = await _repository.ImportarCsvAsync(usuarioId.Value, dto);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [HttpGet("{id:long}/codigos-alternativos")]
    public async Task<IActionResult> ListarCodigosAlternativos(long id)
    {
        var lista = await _codigosAlt.ListarPorProductoAsync(id);
        return Ok(lista);
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpPost("{id:long}/codigos-alternativos")]
    public async Task<IActionResult> AgregarCodigoAlternativo(long id, [FromBody] CrearCodigoAlternativoDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.CodigoBarras))
            return BadRequest(new { mensaje = "El código de barras alternativo es obligatorio." });

        var nuevoId = await _codigosAlt.AgregarAsync(id, dto);
        return Ok(new { id = nuevoId, mensaje = "Código alternativo agregado correctamente." });
    }

    [Authorize(Roles = "ADMIN,SUPERVISOR")]
    [HttpDelete("codigos-alternativos/{codigoId:long}")]
    public async Task<IActionResult> EliminarCodigoAlternativo(long codigoId)
    {
        var ok = await _codigosAlt.EliminarAsync(codigoId);
        if (!ok) return NotFound(new { mensaje = "Código alternativo no encontrado." });
        return Ok(new { mensaje = "Código alternativo eliminado." });
    }
}
