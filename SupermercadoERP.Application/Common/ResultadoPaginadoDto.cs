namespace SupermercadoERP.Application.Common;

public record ResultadoPaginadoDto<T>(
    List<T> Items,
    int TotalRegistros,
    int Page,
    int PageSize
)
{
    public int TotalPaginas => PageSize > 0 ? Math.Max(1, (int)Math.Ceiling(TotalRegistros / (double)PageSize)) : 1;
}
