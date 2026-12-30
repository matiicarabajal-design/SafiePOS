namespace SupermercadoERP.Application.Bultos;

public record BultoDto(
    long Id,
    long ProductoId,
    string ProductoDescripcion,
    string? ProductoCodigoBarras,
    string CodigoBulto,
    string NombreBulto,
    decimal UnidadesPorBulto,
    decimal PrecioUnitario,
    bool Activo
);

public record CrearBultoDto(
    long ProductoId,
    string CodigoBulto,
    string NombreBulto,
    decimal UnidadesPorBulto
);

public interface IBultoRepository
{
    Task<List<BultoDto>> ListarActivosAsync();
    Task<BultoDto?> BuscarPorCodigoAsync(string codigo);
    Task<long> CrearAsync(CrearBultoDto dto);
    Task<bool> DesactivarAsync(long id);
}
