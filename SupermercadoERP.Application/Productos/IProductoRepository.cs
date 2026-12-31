using SupermercadoERP.Application.Common;
using SupermercadoERP.Domain.Entities;

namespace SupermercadoERP.Application.Productos;

public interface IProductoRepository
{
    Task<List<Producto>> ObtenerTodosAsync();
    Task<List<Producto>> ObtenerConPrecioModificadoAsync(DateTimeOffset desdeUtc, int limite = 500);
    Task<ResultadoPaginadoDto<Producto>> BuscarPaginadoAsync(
        string? busqueda = null, long? categoriaId = null, bool soloActivos = true, int page = 1, int pageSize = 50);
    Task<Producto?> ObtenerPorIdAsync(long id);
    Task<Producto?> ObtenerPorCodigoBarrasAsync(string codigoBarras);
    Task<long> CrearAsync(CrearProductoDto dto);
    Task<bool> ActualizarAsync(long id, ActualizarProductoDto dto);
    Task<bool> ActualizarStockMinimoAsync(long id, decimal stockMinimo);
    Task<bool> EliminarAsync(long id);
    Task<List<PreviewAjusteProductoDto>> PreviewAjustePreciosAsync(AjustePreciosRequestDto dto);
    Task<AjustePreciosResultadoDto> AjustarPreciosAsync(long usuarioId, AjustePreciosRequestDto dto);
    Task<AjustePreciosResultadoDto> RevertirAjustePreciosAsync(long historialIdObjetivo, long usuarioId);
    Task<List<HistorialAjustePreciosDto>> ObtenerHistorialAjustesAsync(int limite = 30);
    Task<List<ProductoExportCsvDto>> ObtenerParaExportarCsvAsync(long sucursalId = 1);
    Task<ImportarProductosResultadoDto> PreviewImportarCsvAsync(ImportarProductosCsvRequestDto dto);
    Task<ImportarProductosResultadoDto> ImportarCsvAsync(long usuarioId, ImportarProductosCsvRequestDto dto);
}
