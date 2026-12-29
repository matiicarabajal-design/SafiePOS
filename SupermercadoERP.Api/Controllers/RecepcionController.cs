using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/recepcion")]
[Authorize(Roles = "ADMIN,SUPERVISOR")]
public class RecepcionController : ControllerBase
{
    private readonly IConfiguration _config;
    private static bool _columnasVerificadas;

    public RecepcionController(IConfiguration config)
    {
        _config = config;
    }

    private static async Task AsegurarColumnaMarcaAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand(
            "ALTER TABLE public.productos ADD COLUMN IF NOT EXISTS marca VARCHAR(120);", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string> ObtenerUnidadMedidaDefaultAsync(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT unidad_medida FROM public.productos WHERE unidad_medida IS NOT NULL LIMIT 1;", conn, tx);
        var val = await cmd.ExecuteScalarAsync();
        if (val is string s && !string.IsNullOrWhiteSpace(s))
            return s;
        return "UN";
    }

    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

    private async Task AsegurarColumnasAsync(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        if (_columnasVerificadas) return;
        const string sql = """
            ALTER TABLE productos ADD COLUMN IF NOT EXISTS marca VARCHAR(100);
            ALTER TABLE productos ADD COLUMN IF NOT EXISTS impuesto_provincial_porcentaje NUMERIC(5,2) NOT NULL DEFAULT 0;
            ALTER TABLE productos ADD COLUMN IF NOT EXISTS margen_porcentaje NUMERIC(7,2) NOT NULL DEFAULT 0;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
        _columnasVerificadas = true;
    }

    [HttpGet("buscar")]
    public async Task<IActionResult> BuscarPorCodigo([FromQuery] string codigo)
    {
        var cod = (codigo ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cod))
            return BadRequest(new { error = "Ingresá o escaneá un código de barras." });

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        await AsegurarColumnaMarcaAsync(conn);
        await AsegurarColumnasAsync(conn);

        const string sql = """
            SELECT p.id, p.codigo_barras, p.descripcion, COALESCE(p.marca, ''),
                   GREATEST(COALESCE(p.costo_actual, 0), COALESCE(p.precio_costo, 0)),
                   COALESCE(p.iva_porcentaje, 21),
                   COALESCE(p.impuesto_provincial_porcentaje, 0),
                   COALESCE(p.margen_porcentaje, 0),
                   p.precio_venta,
                   COALESCE(s.cantidad, 0)
            FROM productos p
            LEFT JOIN stock s ON s.producto_id = p.id AND s.sucursal_id = 1
            WHERE p.codigo_barras = @cod
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("cod", cod);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return NotFound(new { encontrado = false });

        return Ok(new
        {
            encontrado = true,
            id = r.GetInt64(0),
            codigoBarras = r.GetString(1),
            descripcion = r.GetString(2),
            marca = r.GetString(3),
            costoUnitario = r.GetDecimal(4),
            ivaPorcentaje = r.GetDecimal(5),
            impuestoProvincialPorcentaje = r.GetDecimal(6),
            margenPorcentaje = r.GetDecimal(7),
            precioVenta = r.GetDecimal(8),
            stockActual = r.GetDecimal(9)
        });
    }

    [HttpGet("generar-codigo")]
    public async Task<IActionResult> GenerarCodigoInterno()
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        await AsegurarColumnaMarcaAsync(conn);

        var rng = Random.Shared;
        for (int intento = 0; intento < 20; intento++)
        {
            // EAN-13 interno: prefijo 200 + 9 dígitos + dígito verificador
            var base12 = "200" + rng.Next(100_000_000, 999_999_999).ToString();
            var ean13 = base12 + CalcularDigitoEan13(base12);

            await using var cmd = new NpgsqlCommand("SELECT 1 FROM productos WHERE codigo_barras = @c LIMIT 1;", conn);
            cmd.Parameters.AddWithValue("c", ean13);
            var existe = await cmd.ExecuteScalarAsync();
            if (existe is null)
                return Ok(new { codigoBarras = ean13 });
        }

        return StatusCode(500, new { error = "No se pudo generar un código interno único." });
    }

    public record RecepcionRapidaRequest(
        string CodigoBarras,
        string Descripcion,
        string? Marca,
        decimal CantidadRecibida,
        decimal CostoUnitario,
        bool AplicarIva,
        decimal IvaPorcentaje,
        decimal ImpuestoProvincialPorcentaje,
        decimal MargenPorcentaje,
        long? CategoriaId = null
    );

    [HttpPost("registrar")]
    public async Task<IActionResult> RegistrarRecepcion([FromBody] RecepcionRapidaRequest req)
    {
        var codigo = (req.CodigoBarras ?? string.Empty).Trim();
        var desc = (req.Descripcion ?? string.Empty).Trim();
        var marca = string.IsNullOrWhiteSpace(req.Marca) ? null : req.Marca.Trim();

        if (string.IsNullOrEmpty(codigo))
            return BadRequest(new { error = "El código de barras es obligatorio (escaneá uno o generá uno interno)." });
        if (string.IsNullOrEmpty(desc))
            return BadRequest(new { error = "La descripción del producto es obligatoria." });
        if (req.CantidadRecibida < 0)
            return BadRequest(new { error = "La cantidad recibida no puede ser negativa." });
        if (req.CostoUnitario <= 0)
            return BadRequest(new { error = "El costo unitario debe ser mayor a 0." });
        if (req.ImpuestoProvincialPorcentaje < 0 || req.MargenPorcentaje < 0)
            return BadRequest(new { error = "Los impuestos y el margen no pueden ser negativos." });

        var ivaEfectivo = req.AplicarIva ? Math.Max(0m, req.IvaPorcentaje) : 0m;
        var costoConImpuestos = req.CostoUnitario * (1m + (ivaEfectivo / 100m) + (req.ImpuestoProvincialPorcentaje / 100m));
        var precioVenta = Math.Round(costoConImpuestos * (1m + (req.MargenPorcentaje / 100m)), 2, MidpointRounding.AwayFromZero);

        var uidStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        long usuarioId = long.TryParse(uidStr, out var parsedUid) ? parsedUid : 1;

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync();
        await AsegurarColumnaMarcaAsync(conn);
        await using var tx = await conn.BeginTransactionAsync();
        await AsegurarColumnasAsync(conn, tx);

        long productoId;
        bool esNuevo;

        await using (var cmdFind = new NpgsqlCommand("SELECT id FROM productos WHERE codigo_barras = @c FOR UPDATE;", conn, tx))
        {
            cmdFind.Parameters.AddWithValue("c", codigo);
            var existing = await cmdFind.ExecuteScalarAsync();
            if (existing is not null && existing != DBNull.Value)
            {
                productoId = Convert.ToInt64(existing);
                esNuevo = false;

                const string sqlUpd = """
                    UPDATE productos
                    SET descripcion = @desc,
                        marca = COALESCE(@marca, marca),
                        costo_actual = @costo,
                        precio_costo = @costo,
                        iva_porcentaje = @iva,
                        impuesto_provincial_porcentaje = @imp_prov,
                        margen_porcentaje = @margen,
                        precio_venta = @pv,
                        activo = true,
                        actualizado_en = now()
                    WHERE id = @id;
                    """;
                await using var cmdUpd = new NpgsqlCommand(sqlUpd, conn, tx);
                cmdUpd.Parameters.AddWithValue("desc", desc);
                cmdUpd.Parameters.AddWithValue("marca", (object?)marca ?? DBNull.Value);
                cmdUpd.Parameters.AddWithValue("costo", req.CostoUnitario);
                cmdUpd.Parameters.AddWithValue("iva", ivaEfectivo);
                cmdUpd.Parameters.AddWithValue("imp_prov", req.ImpuestoProvincialPorcentaje);
                cmdUpd.Parameters.AddWithValue("margen", req.MargenPorcentaje);
                cmdUpd.Parameters.AddWithValue("pv", precioVenta);
                cmdUpd.Parameters.AddWithValue("id", productoId);
                await cmdUpd.ExecuteNonQueryAsync();
            }
            else
            {
                esNuevo = true;
                long? catId = req.CategoriaId;
                if (!catId.HasValue || catId <= 0)
                {
                    await using var cmdCat = new NpgsqlCommand("SELECT id FROM categorias ORDER BY id ASC LIMIT 1;", conn, tx);
                    var firstCat = await cmdCat.ExecuteScalarAsync();
                    if (firstCat is not null && firstCat != DBNull.Value)
                        catId = Convert.ToInt64(firstCat);
                }

                const string sqlIns = """
                    INSERT INTO productos
                        (categoria_id, codigo_barras, descripcion, marca, unidad_medida,
                         costo_actual, precio_costo, iva_porcentaje, impuesto_provincial_porcentaje,
                         margen_porcentaje, precio_venta, stock_minimo, activo)
                    VALUES
                        (@cat, @cod, @desc, @marca, @umed,
                         @costo, @costo, @iva, @imp_prov,
                         @margen, @pv, 0, true)
                    RETURNING id;
                    """;
                await using var cmdIns = new NpgsqlCommand(sqlIns, conn, tx);
                cmdIns.Parameters.AddWithValue("cat", (object?)catId ?? DBNull.Value);
                cmdIns.Parameters.AddWithValue("cod", codigo);
                var umed = await ObtenerUnidadMedidaDefaultAsync(conn, tx);
            cmdIns.Parameters.AddWithValue("umed", umed);
            cmdIns.Parameters.AddWithValue("desc", desc);
                cmdIns.Parameters.AddWithValue("marca", (object?)marca ?? DBNull.Value);
                cmdIns.Parameters.AddWithValue("costo", req.CostoUnitario);
                cmdIns.Parameters.AddWithValue("iva", ivaEfectivo);
                cmdIns.Parameters.AddWithValue("imp_prov", req.ImpuestoProvincialPorcentaje);
                cmdIns.Parameters.AddWithValue("margen", req.MargenPorcentaje);
                cmdIns.Parameters.AddWithValue("pv", precioVenta);
                productoId = Convert.ToInt64(await cmdIns.ExecuteScalarAsync());
            }
        }

        if (req.CantidadRecibida > 0)
        {
            const string sqlStock = """
                INSERT INTO stock (sucursal_id, producto_id, cantidad, actualizado_en)
                VALUES (1, @pid, @cant, now())
                ON CONFLICT (sucursal_id, producto_id)
                DO UPDATE SET cantidad = stock.cantidad + @cant,
                              actualizado_en = now();
                """;
            await using (var cmdStock = new NpgsqlCommand(sqlStock, conn, tx))
            {
                cmdStock.Parameters.AddWithValue("pid", productoId);
                cmdStock.Parameters.AddWithValue("cant", req.CantidadRecibida);
                await cmdStock.ExecuteNonQueryAsync();
            }

            const string sqlMov = """
                INSERT INTO movimientos_stock (sucursal_id, producto_id, usuario_id, tipo, cantidad, referencia_id, motivo)
                VALUES (1, @pid, @uid, 'COMPRA', @cant, NULL, @motivo);
                """;
            await using (var cmdMov = new NpgsqlCommand(sqlMov, conn, tx))
            {
                cmdMov.Parameters.AddWithValue("pid", productoId);
                cmdMov.Parameters.AddWithValue("uid", usuarioId);
                cmdMov.Parameters.AddWithValue("cant", req.CantidadRecibida);
                cmdMov.Parameters.AddWithValue("motivo", $"Recepción rápida (Costo: ${req.CostoUnitario:N2}, IVA: {ivaEfectivo:0.##}%, Imp.Prov: {req.ImpuestoProvincialPorcentaje:0.##}%, Margen: {req.MargenPorcentaje:0.##}%)");
                await cmdMov.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();

        var accion = esNuevo ? "creado" : "actualizado";
        return Ok(new
        {
            productoId,
            codigoBarras = codigo,
            precioVenta,
            esNuevo,
            mensaje = $"Producto {accion} ({codigo}). Precio de venta: $ {precioVenta:N2}. Stock sumado: +{req.CantidadRecibida:0.###}."
        });
    }

    private static int CalcularDigitoEan13(string base12)
    {
        int suma = 0;
        for (int i = 0; i < 12; i++)
        {
            int d = base12[i] - '0';
            suma += (i % 2 == 0) ? d : d * 3;
        }
        return (10 - (suma % 10)) % 10;
    }
}
