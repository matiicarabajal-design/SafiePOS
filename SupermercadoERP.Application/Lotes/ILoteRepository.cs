namespace SupermercadoERP.Application.Lotes;

public record CrearLoteDto(
    long ProductoId,
    string NumeroLote,
    DateOnly FechaVencimiento,
    decimal CantidadActual,
    string? Observaciones
);

public record LotePorVencerDto(
    long Id,
    long ProductoId,
    string Producto,
    string NumeroLote,
    DateOnly FechaVencimiento,
    decimal CantidadActual,
    int DiasRestantes,
    bool Vencido
);

public interface ILoteRepository
{
    Task<long> CrearAsync(CrearLoteDto dto);
    Task<int> ObtenerDiasAlertaAsync();
    Task GuardarDiasAlertaAsync(int diasAlerta);
    Task<List<LotePorVencerDto>> ListarPorVencerAsync(int? dias = null);
    Task<bool> DesactivarAsync(long id);
}
