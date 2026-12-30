namespace SupermercadoERP.Application.Gastos;

public record GastoOperativoDto(
    long Id,
    DateOnly Fecha,
    string Categoria,
    string Descripcion,
    decimal Monto,
    string MedioPago,
    string UsuarioNombre,
    DateTimeOffset CreadoEn
);

public record CrearGastoOperativoDto(
    DateOnly Fecha,
    string Categoria,
    string Descripcion,
    decimal Monto,
    string MedioPago
);

public record GastoPorCategoriaDto(
    string Categoria,
    decimal Total
);

public record ResultadoNetoDto(
    DateOnly Desde,
    DateOnly Hasta,
    decimal VentasTotales,
    decimal CostoMercaderia,
    decimal GananciaBruta,
    decimal GastosOperativos,
    decimal ResultadoNeto,
    decimal MargenNetoPorcentaje,
    List<GastoPorCategoriaDto> GastosPorCategoria
);

public interface IGastoRepository
{
    Task<List<GastoOperativoDto>> ListarAsync(DateOnly desde, DateOnly hasta);
    Task<long> CrearAsync(long usuarioId, CrearGastoOperativoDto dto);
    Task<bool> EliminarAsync(long id);
    Task<ResultadoNetoDto> ObtenerResultadoNetoAsync(DateOnly desde, DateOnly hasta);
}
