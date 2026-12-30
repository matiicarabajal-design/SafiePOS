using Npgsql;

namespace SupermercadoERP.Api.Services;

public record ContingenciaFiscalItem(
    long Id,
    long VentaId,
    decimal TotalVenta,
    string Estado,
    int Intentos,
    string UltimoError,
    DateTimeOffset CreadoEn,
    DateTimeOffset ActualizadoEn
);

public class FiscalContingenciaService
{
    private readonly IConfiguration _config;
    private readonly AfipService _afip;
    private static bool _tablaVerificada;

    public FiscalContingenciaService(IConfiguration config, AfipService afip)
    {
        _config = config;
        _afip = afip;
    }

    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

    public async Task AsegurarTablaAsync(CancellationToken ct = default)
    {
        if (_tablaVerificada) return;

        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            CREATE TABLE IF NOT EXISTS public.cola_contingencia_fiscal (
                id BIGSERIAL PRIMARY KEY,
                venta_id BIGINT NOT NULL UNIQUE,
                estado VARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
                intentos INT NOT NULL DEFAULT 1,
                ultimo_error TEXT NOT NULL DEFAULT '',
                creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
        _tablaVerificada = true;
    }

    public async Task EncolarAsync(long ventaId, string error, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            INSERT INTO public.cola_contingencia_fiscal (venta_id, estado, intentos, ultimo_error, creado_en, actualizado_en)
            VALUES (@vid, 'PENDIENTE', 1, @err, NOW(), NOW())
            ON CONFLICT (venta_id) DO UPDATE
            SET estado = 'PENDIENTE',
                intentos = public.cola_contingencia_fiscal.intentos + 1,
                ultimo_error = EXCLUDED.ultimo_error,
                actualizado_en = NOW();
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        cmd.Parameters.AddWithValue("err", error ?? "Error de comunicación con ARCA");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task MarcarEmitidoAsync(long ventaId, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            UPDATE public.cola_contingencia_fiscal
            SET estado = 'EMITIDO', ultimo_error = '', actualizado_en = NOW()
            WHERE venta_id = @vid;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<ContingenciaFiscalItem>> ListarAsync(int limite = 50, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            SELECT c.id, c.venta_id, COALESCE(v.total, 0), c.estado, c.intentos,
                   c.ultimo_error, c.creado_en, c.actualizado_en
            FROM public.cola_contingencia_fiscal c
            LEFT JOIN public.ventas v ON v.id = c.venta_id
            ORDER BY CASE WHEN c.estado = 'PENDIENTE' THEN 0 ELSE 1 END, c.actualizado_en DESC
            LIMIT @lim;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limite, 1, 200));

        var lista = new List<ContingenciaFiscalItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            lista.Add(new ContingenciaFiscalItem(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetDecimal(2),
                r.GetString(3),
                r.GetInt32(4),
                r.IsDBNull(5) ? "" : r.GetString(5),
                r.GetFieldValue<DateTimeOffset>(6),
                r.GetFieldValue<DateTimeOffset>(7)
            ));
        }
        return lista;
    }

    public async Task<(int Emitidos, int Pendientes)> ProcesarPendientesAsync(CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        var pendientesIds = new List<long>();

        await using (var conn = new NpgsqlConnection(ConnStr))
        {
            await conn.OpenAsync(ct);
            const string sql = """
                SELECT venta_id
                FROM public.cola_contingencia_fiscal
                WHERE estado = 'PENDIENTE'
                ORDER BY creado_en ASC
                LIMIT 20;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                pendientesIds.Add(r.GetInt64(0));
        }

        int emitidos = 0;
        int siguenPendientes = 0;

        foreach (var ventaId in pendientesIds)
        {
            try
            {
                await _afip.EmitirFacturaVentaAsync(ventaId, ct);
                await MarcarEmitidoAsync(ventaId, ct);
                emitidos++;
            }
            catch (AfipRechazoException ex)
            {
                await MarcarRechazadoAsync(ventaId, ex.Message, ct);
            }
            catch (Exception ex)
            {
                await EncolarAsync(ventaId, ex.Message, ct);
                siguenPendientes++;
            }
        }

        return (emitidos, siguenPendientes);
    }

    public async Task MarcarRechazadoAsync(long ventaId, string error, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            UPDATE public.cola_contingencia_fiscal
            SET estado = 'RECHAZADO', ultimo_error = @err, actualizado_en = NOW()
            WHERE venta_id = @vid;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        cmd.Parameters.AddWithValue("err", error ?? "Rechazo fiscal de ARCA");
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public class FiscalContingenciaWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FiscalContingenciaWorker> _logger;

    public FiscalContingenciaWorker(IServiceScopeFactory scopeFactory, ILogger<FiscalContingenciaWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<FiscalContingenciaService>();
                var (emitidos, pendientes) = await svc.ProcesarPendientesAsync(stoppingToken);
                if (emitidos > 0 || pendientes > 0)
                {
                    _logger.LogInformation("Contingencia ARCA procesada: {Emitidos} emitidos, {Pendientes} pendientes.", emitidos, pendientes);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en FiscalContingenciaWorker.");
            }
        }
    }
}
