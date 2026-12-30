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

public interface IDashboardRepository
{
    Task<DashboardResumenDto> ObtenerResumenAsync(long sucursalId = 1);
}
