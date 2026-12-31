namespace SupermercadoERP.Application.Configuracion;

public static class PoliticasAnulacionFiado
{
    public const string Elegible = "ELEGIBLE";
    public const string SaldoAFavor = "SALDO_A_FAVOR";
    public const string DevolverEfectivo = "DEVOLVER_EFECTIVO";
    public const string SoloDevoluciones = "SOLO_DEVOLUCIONES";

    public static bool EsValida(string? valor) =>
        Normalizar(valor) is not null;

    public static string? Normalizar(string? valor) => (valor ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        Elegible => Elegible,
        SaldoAFavor => SaldoAFavor,
        DevolverEfectivo => DevolverEfectivo,
        SoloDevoluciones => SoloDevoluciones,
        _ => null
    };
}

public record ConfiguracionOperativaDto(
    bool PermitirVentaSinStock,
    bool ArqueoCiegoCajero,
    decimal TopeConsumidorFinalSinDni,
    bool FacturarAutomaticoAlCobrar,
    string? BackupCarpetaExterna = null,
    string PoliticaAnulacionFiadoPagado = PoliticasAnulacionFiado.Elegible
);

public interface IConfiguracionOperativaRepository
{
    Task<ConfiguracionOperativaDto> ObtenerAsync();
    Task GuardarAsync(ConfiguracionOperativaDto dto);
}
