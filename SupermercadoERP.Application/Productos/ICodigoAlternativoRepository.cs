namespace SupermercadoERP.Application.Productos;

public record CodigoAlternativoDto(
    long Id,
    long ProductoId,
    string CodigoBarras,
    string? DescripcionPresentacion
);

public record CrearCodigoAlternativoDto(
    string CodigoBarras,
    string? DescripcionPresentacion
);

public interface ICodigoAlternativoRepository
{
    Task<List<CodigoAlternativoDto>> ListarPorProductoAsync(long productoId);
    Task<long> AgregarAsync(long productoId, CrearCodigoAlternativoDto dto);
    Task<bool> EliminarAsync(long codigoId);
}
