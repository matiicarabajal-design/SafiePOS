namespace SupermercadoERP.Application.Promociones;

public record ListaPrecioDto(
    long Id,
    string Nombre,
    decimal AjustePorcentaje,
    bool EsDefault,
    bool Activa
);

public record CrearListaPrecioDto(
    string Nombre,
    decimal AjustePorcentaje,
    bool EsDefault = false
);

public record PromocionDto(
    long Id,
    string Nombre,
    string Tipo,
    long? ProductoId,
    long? CategoriaId,
    decimal CantidadMinima,
    int? LlevaN,
    int? PagaM,
    decimal DescuentoPorcentaje,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    bool Activa
);

public record CrearPromocionDto(
    string Nombre,
    string Tipo,
    long? ProductoId,
    long? CategoriaId,
    decimal CantidadMinima,
    int? LlevaN,
    int? PagaM,
    decimal DescuentoPorcentaje,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta
);

public interface IPromocionRepository
{
    Task<List<ListaPrecioDto>> ListarListasPreciosAsync();
    Task<long> CrearListaPrecioAsync(CrearListaPrecioDto dto);
    Task<bool> DesactivarListaPrecioAsync(long id);
    Task<List<PromocionDto>> ListarPromocionesAsync();
    Task<long> CrearPromocionAsync(CrearPromocionDto dto);
    Task<bool> DesactivarPromocionAsync(long id);
    Task<List<PromocionComboDto>> ListarCombosAsync();
    Task<long> CrearComboAsync(CrearPromocionComboDto dto);
    Task<bool> DesactivarComboAsync(long id);
}
