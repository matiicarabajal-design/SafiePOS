namespace SupermercadoERP.Application.Tarjetas;

public record TarjetaSubmedioDto(
    long Id,
    short MedioPagoId,
    string MedioPagoNombre,
    string Nombre,
    decimal DescuentoPorcentaje,
    string DiasVigencia,
    bool AplicaHoy,
    bool Activa
);

public record GuardarTarjetaDto(
    short MedioPagoId,
    string Nombre,
    decimal DescuentoPorcentaje,
    string DiasVigencia,
    bool Activa = true
);

public record ResumenTarjetaDto(
    short MedioPagoId,
    string MedioPagoNombre,
    long? TarjetaId,
    string TarjetaNombre,
    int CantidadOperaciones,
    decimal MontoTotal
);

public static class TarjetaRules
{
    public static bool AplicaEnFecha(string? diasVigencia, DateTime fecha)
    {
        if (string.IsNullOrWhiteSpace(diasVigencia)) return true;
        var norm = diasVigencia.Trim().ToUpperInvariant();
        if (norm is "TODOS" or "ALL") return true;

        var codigoHoy = fecha.DayOfWeek switch
        {
            DayOfWeek.Monday => "LUN",
            DayOfWeek.Tuesday => "MAR",
            DayOfWeek.Wednesday => "MIE",
            DayOfWeek.Thursday => "JUE",
            DayOfWeek.Friday => "VIE",
            DayOfWeek.Saturday => "SAB",
            DayOfWeek.Sunday => "DOM",
            _ => ""
        };

        return norm.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                   .Any(d => d == codigoHoy);
    }
}

public interface ITarjetaRepository
{
    Task<List<TarjetaSubmedioDto>> ListarAsync(bool incluirInactivas);
    Task<long> CrearAsync(GuardarTarjetaDto dto);
    Task<bool> ActualizarAsync(long id, GuardarTarjetaDto dto);
    Task<bool> DesactivarAsync(long id);
    Task<List<ResumenTarjetaDto>> ObtenerResumenAsync(DateOnly desde, DateOnly hasta);
}
