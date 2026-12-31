namespace SupermercadoERP.Application.Dashboard;

public record DashboardResumenDto(
    decimal VentasHoy,
    int CantidadVentasHoy,
    decimal TicketPromedio,
    int StockBajo,
    int LotesPorVencer,
    int LotesVencidos,
    int DiasAlerta
);

public record ResumenOperativoDto(
    int CajasAbiertas,
    int StockBajo,
    int LotesPorVencer,
    int LotesVencidos,
    int DiasAlerta,
    int ContracargosPendientes
);

public interface IDashboardRepository
{
    Task<DashboardResumenDto> ObtenerResumenAsync(long sucursalId = 1);
    Task<ResumenOperativoDto> ObtenerResumenOperativoAsync(long sucursalId = 1);
}
