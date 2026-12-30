namespace SupermercadoERP.Application.Inventario;

public record InventarioFisicoItemDto(
    long Id,
    long ProductoId,
    string CodigoBarras,
    string Descripcion,
    decimal StockTeorico,
    decimal StockContado,
    decimal CostoUnitario,
    decimal Diferencia,
    decimal DiferenciaValor
);

public record InventarioFisicoDto(
    long Id,
    long SucursalId,
    long UsuarioId,
    string UsuarioNombre,
    string Estado,
    string? Observaciones,
    decimal TotalDiferenciaValor,
    DateTimeOffset CreadoEn,
    DateTimeOffset? AplicadoEn,
    List<InventarioFisicoItemDto> Items
);

public record RegistrarConteoItemDto(
    long? ProductoId,
    string? CodigoBarras,
    decimal CantidadContada,
    bool Sumar = false
);

public record AplicarInventarioResultadoDto(
    long InventarioId,
    int ItemsAjustados,
    decimal DiferenciaValorTotal,
    string Mensaje
);

public record LoteDisponibleFefo(long LoteId, DateOnly FechaVencimiento, decimal CantidadActual);
public record ConsumoLoteFefo(long LoteId, decimal CantidadConsumida);

/// <summary>
/// Motor puro FEFO (First-Expired, First-Out) para distribuir ventas sobre lotes activos.
/// </summary>
public static class FefoAllocator
{
    public static List<ConsumoLoteFefo> DistribuirConsumo(
        IEnumerable<LoteDisponibleFefo> lotesActivos,
        decimal cantidadVendida)
    {
        var resultado = new List<ConsumoLoteFefo>();
        if (cantidadVendida <= 0m) return resultado;

        var restante = cantidadVendida;
        foreach (var lote in lotesActivos
                     .Where(l => l.CantidadActual > 0m)
                     .OrderBy(l => l.FechaVencimiento)
                     .ThenBy(l => l.LoteId))
        {
            if (restante <= 0m) break;
            var consumir = Math.Min(lote.CantidadActual, restante);
            resultado.Add(new ConsumoLoteFefo(lote.LoteId, consumir));
            restante -= consumir;
        }

        return resultado;
    }
}

public interface IInventarioRepository
{
    Task<InventarioFisicoDto?> ObtenerAbiertoAsync(long sucursalId = 1);
    Task<List<InventarioFisicoDto>> ListarRecientesAsync(int limite = 20);
    Task<InventarioFisicoDto> AbrirAsync(long sucursalId, long usuarioId, string? observaciones);
    Task<InventarioFisicoDto> RegistrarConteoAsync(long inventarioId, RegistrarConteoItemDto dto);
    Task<AplicarInventarioResultadoDto> AplicarAsync(long inventarioId, long usuarioId);
    Task<bool> CancelarAsync(long inventarioId);
}
