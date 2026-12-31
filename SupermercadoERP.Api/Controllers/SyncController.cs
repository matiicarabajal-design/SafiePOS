using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SupermercadoERP.Application.Offline;
using SupermercadoERP.Application.Promociones;

namespace SupermercadoERP.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/sync")]
public class SyncController : ControllerBase
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly IPromocionRepository _promos;

    public SyncController(NpgsqlDataSource dataSource, IPromocionRepository promos)
    {
        _dataSource = dataSource;
        _promos = promos;
    }

    /// <summary>
    /// Snapshot completo o delta incremental de catálogo, listas, promociones y combos
    /// para alimentar el caché SQLite offline de cada caja.
    /// </summary>
    [HttpGet("catalogo")]
    public async Task<ActionResult<SyncCatalogoResponseDto>> ObtenerCatalogo([FromQuery] DateTimeOffset? desde = null)
    {
        var servidorEn = DateTimeOffset.UtcNow;
        var productos = new List<ProductoSyncDto>();
        var altsPorProd = new Dictionary<long, List<string>>();

        await using var conn = await _dataSource.OpenConnectionAsync();

        await using (var cmdAlt = new NpgsqlCommand(
            "SELECT producto_id, codigo_barras FROM public.producto_codigos_alternativos;", conn))
        {
            await using var ra = await cmdAlt.ExecuteReaderAsync();
            while (await ra.ReadAsync())
            {
                var pid = ra.GetInt64(0);
                if (!altsPorProd.TryGetValue(pid, out var l))
                {
                    l = new List<string>();
                    altsPorProd[pid] = l;
                }
                l.Add(ra.GetString(1));
            }
        }

        var sql = desde.HasValue
            ? """
              SELECT id, codigo_barras, descripcion, categoria_id, unidad_medida,
                     precio_venta, precio_costo, COALESCE(iva_porcentaje, 21), activo,
                     COALESCE(actualizado_en, NOW())
              FROM public.productos
              WHERE COALESCE(actualizado_en, NOW()) >= @desde
              ORDER BY id;
              """
            : """
              SELECT id, codigo_barras, descripcion, categoria_id, unidad_medida,
                     precio_venta, precio_costo, COALESCE(iva_porcentaje, 21), activo,
                     COALESCE(actualizado_en, NOW())
              FROM public.productos
              WHERE activo = TRUE
              ORDER BY id;
              """;

        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            if (desde.HasValue)
                cmd.Parameters.AddWithValue("desde", desde.Value);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var id = r.GetInt64(0);
                productos.Add(new ProductoSyncDto(
                    Id: id,
                    CodigoBarras: r.IsDBNull(1) ? string.Empty : r.GetString(1),
                    CodigosAlternativos: altsPorProd.GetValueOrDefault(id) ?? new List<string>(),
                    Descripcion: r.GetString(2),
                    CategoriaId: r.IsDBNull(3) ? null : r.GetInt64(3),
                    UnidadMedida: r.IsDBNull(4) ? "UN" : r.GetString(4),
                    PrecioVenta: r.GetDecimal(5),
                    CostoUnitario: r.GetDecimal(6),
                    IvaPorcentaje: r.GetDecimal(7),
                    Activo: r.GetBoolean(8),
                    ActualizadoEn: r.GetFieldValue<DateTimeOffset>(9)));
            }
        }

        var listas = await _promos.ListarListasPreciosAsync();
        var promos = await _promos.ListarPromocionesAsync();
        var combos = await _promos.ListarCombosAsync();

        return Ok(new SyncCatalogoResponseDto(servidorEn, desde.HasValue, productos, listas, promos, combos));
    }
}
