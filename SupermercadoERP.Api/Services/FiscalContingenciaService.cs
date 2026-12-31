using System.Collections.Concurrent;
using Npgsql;
using NpgsqlTypes;

namespace SupermercadoERP.Api.Services;

public record ContingenciaFiscalItem(
    long Id,
    long VentaId,
    decimal TotalVenta,
    string Estado,
    int Intentos,
    string UltimoError,
    DateTimeOffset CreadoEn,
    DateTimeOffset ActualizadoEn,
    string TipoComprobante = "FACTURA",
    long? DevolucionId = null
);

public class FiscalContingenciaService
{
    private readonly IConfiguration _config;
    private readonly AfipService _afip;
    private static readonly ConcurrentDictionary<string, bool> TablasVerificadas = new();

    public FiscalContingenciaService(IConfiguration config, AfipService afip)
    {
        _config = config;
        _afip = afip;
    }

    private string ConnStr => _config.GetConnectionString("DefaultConnection")!;

    public async Task AsegurarTablaAsync(CancellationToken ct = default)
    {
        var cs = ConnStr;
        if (TablasVerificadas.ContainsKey(cs)) return;

        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        const string sql = """
            CREATE TABLE IF NOT EXISTS public.cola_contingencia_fiscal (
                id BIGSERIAL PRIMARY KEY,
                venta_id BIGINT NOT NULL,
                tipo_comprobante VARCHAR(20) NOT NULL DEFAULT 'FACTURA',
                devolucion_id BIGINT NULL REFERENCES public.devoluciones(id),
                monto NUMERIC(14,2) NULL,
                estado VARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
                intentos INT NOT NULL DEFAULT 1,
                ultimo_error TEXT NOT NULL DEFAULT '',
                creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
            ALTER TABLE public.cola_contingencia_fiscal
                DROP CONSTRAINT IF EXISTS cola_contingencia_fiscal_venta_id_key;
            ALTER TABLE public.cola_contingencia_fiscal
                ADD COLUMN IF NOT EXISTS tipo_comprobante VARCHAR(20) NOT NULL DEFAULT 'FACTURA';
            ALTER TABLE public.cola_contingencia_fiscal
                ADD COLUMN IF NOT EXISTS devolucion_id BIGINT NULL REFERENCES public.devoluciones(id);
            ALTER TABLE public.cola_contingencia_fiscal
                ADD COLUMN IF NOT EXISTS monto NUMERIC(14,2) NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_factura_venta
                ON public.cola_contingencia_fiscal (venta_id)
                WHERE tipo_comprobante = 'FACTURA';
            CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_nc_anulacion
                ON public.cola_contingencia_fiscal (venta_id)
                WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_nc_devolucion
                ON public.cola_contingencia_fiscal (devolucion_id)
                WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NOT NULL;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
        TablasVerificadas[cs] = true;
    }

    public async Task EncolarAsync(long ventaId, string error, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            INSERT INTO public.cola_contingencia_fiscal (venta_id, tipo_comprobante, devolucion_id, monto, estado, intentos, ultimo_error, creado_en, actualizado_en)
            VALUES (@vid, 'FACTURA', NULL, NULL, 'PENDIENTE', 1, @err, NOW(), NOW())
            ON CONFLICT (venta_id) WHERE tipo_comprobante = 'FACTURA' DO UPDATE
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

    public async Task EncolarNotaCreditoAsync(long ventaId, long? devolucionId, decimal? monto, string error, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);

        string sql = devolucionId.HasValue
            ? """
              INSERT INTO public.cola_contingencia_fiscal (venta_id, tipo_comprobante, devolucion_id, monto, estado, intentos, ultimo_error, creado_en, actualizado_en)
              VALUES (@vid, 'NOTA_CREDITO', @did, @monto, 'PENDIENTE', 1, @err, NOW(), NOW())
              ON CONFLICT (devolucion_id) WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NOT NULL DO UPDATE
              SET estado = 'PENDIENTE',
                  monto = COALESCE(EXCLUDED.monto, public.cola_contingencia_fiscal.monto),
                  intentos = public.cola_contingencia_fiscal.intentos + 1,
                  ultimo_error = EXCLUDED.ultimo_error,
                  actualizado_en = NOW();
              """
            : """
              INSERT INTO public.cola_contingencia_fiscal (venta_id, tipo_comprobante, devolucion_id, monto, estado, intentos, ultimo_error, creado_en, actualizado_en)
              VALUES (@vid, 'NOTA_CREDITO', NULL, @monto, 'PENDIENTE', 1, @err, NOW(), NOW())
              ON CONFLICT (venta_id) WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NULL DO UPDATE
              SET estado = 'PENDIENTE',
                  monto = COALESCE(EXCLUDED.monto, public.cola_contingencia_fiscal.monto),
                  intentos = public.cola_contingencia_fiscal.intentos + 1,
                  ultimo_error = EXCLUDED.ultimo_error,
                  actualizado_en = NOW();
              """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        if (devolucionId.HasValue)
            cmd.Parameters.AddWithValue("did", devolucionId.Value);
        cmd.Parameters.Add("monto", NpgsqlDbType.Numeric).Value = (object?)monto ?? DBNull.Value;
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
            WHERE venta_id = @vid AND tipo_comprobante = 'FACTURA';
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task MarcarNotaCreditoEmitidaAsync(long ventaId, long? devolucionId, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        string sql = devolucionId.HasValue
            ? """
              UPDATE public.cola_contingencia_fiscal
              SET estado = 'EMITIDO', ultimo_error = '', actualizado_en = NOW()
              WHERE venta_id = @vid AND tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id = @did;
              """
            : """
              UPDATE public.cola_contingencia_fiscal
              SET estado = 'EMITIDO', ultimo_error = '', actualizado_en = NOW()
              WHERE venta_id = @vid AND tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NULL;
              """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        if (devolucionId.HasValue) cmd.Parameters.AddWithValue("did", devolucionId.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CancelarFacturaPendientePorAnulacionAsync(long ventaId, CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            UPDATE public.cola_contingencia_fiscal
            SET estado = 'CANCELADO',
                ultimo_error = 'Venta anulada: emisión de factura cancelada.',
                actualizado_en = NOW()
            WHERE venta_id = @vid
              AND tipo_comprobante = 'FACTURA'
              AND estado = 'PENDIENTE';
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
            SELECT c.id,
                   c.venta_id,
                   COALESCE(c.monto, d.total_reintegrado, v.total, 0) AS total_mostrar,
                   c.estado,
                   c.intentos,
                   c.ultimo_error,
                   c.creado_en,
                   c.actualizado_en,
                   c.tipo_comprobante,
                   c.devolucion_id
            FROM public.cola_contingencia_fiscal c
            LEFT JOIN public.ventas v ON v.id = c.venta_id
            LEFT JOIN public.devoluciones d ON d.id = c.devolucion_id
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
                r.GetFieldValue<DateTimeOffset>(7),
                r.GetString(8),
                r.IsDBNull(9) ? null : r.GetInt64(9)
            ));
        }
        return lista;
    }

    public async Task<(int Emitidos, int Pendientes)> ProcesarPendientesAsync(CancellationToken ct = default)
    {
        await AsegurarTablaAsync(ct);
        var pendientes = new List<(long Id, long VentaId, string Tipo, long? DevolucionId, decimal? Monto, string EstadoVenta)>();

        await using (var conn = new NpgsqlConnection(ConnStr))
        {
            await conn.OpenAsync(ct);
            const string sql = """
                SELECT c.id, c.venta_id, c.tipo_comprobante, c.devolucion_id, c.monto, COALESCE(v.estado, 'COMPLETADA')
                FROM public.cola_contingencia_fiscal c
                LEFT JOIN public.ventas v ON v.id = c.venta_id
                WHERE c.estado = 'PENDIENTE'
                ORDER BY c.creado_en ASC
                LIMIT 20;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                pendientes.Add((
                    r.GetInt64(0),
                    r.GetInt64(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetDecimal(4),
                    r.GetString(5)
                ));
            }
        }

        int emitidos = 0;
        int siguenPendientes = 0;

        foreach (var item in pendientes)
        {
            try
            {
                if (string.Equals(item.Tipo, "FACTURA", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(item.EstadoVenta, "COMPLETADA", StringComparison.OrdinalIgnoreCase))
                    {
                        await ActualizarEstadoPorIdAsync(item.Id, "CANCELADO",
                            $"Venta #{item.VentaId} en estado {item.EstadoVenta}: emisión cancelada.", incrementarIntento: false, ct);
                        continue;
                    }

                    await _afip.EmitirFacturaVentaAsync(item.VentaId, ct);
                    await ActualizarEstadoPorIdAsync(item.Id, "EMITIDO", "", incrementarIntento: false, ct);
                    emitidos++;
                }
                else
                {
                    await _afip.EmitirNotaCreditoVentaAsync(item.VentaId, item.DevolucionId, ct, item.Monto);
                    await ActualizarEstadoPorIdAsync(item.Id, "EMITIDO", "", incrementarIntento: false, ct);
                    emitidos++;
                }
            }
            catch (AfipRechazoException ex)
            {
                await ActualizarEstadoPorIdAsync(item.Id, "RECHAZADO", ex.Message, incrementarIntento: false, ct);
            }
            catch (Exception ex)
            {
                await ActualizarEstadoPorIdAsync(item.Id, "PENDIENTE", ex.Message, incrementarIntento: true, ct);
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
            WHERE venta_id = @vid AND tipo_comprobante = 'FACTURA';
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("vid", ventaId);
        cmd.Parameters.AddWithValue("err", error ?? "Rechazo fiscal de ARCA");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task ActualizarEstadoPorIdAsync(long id, string estado, string error, bool incrementarIntento, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(ConnStr);
        await conn.OpenAsync(ct);
        string sql = incrementarIntento
            ? """
              UPDATE public.cola_contingencia_fiscal
              SET estado = @est, intentos = intentos + 1, ultimo_error = @err, actualizado_en = NOW()
              WHERE id = @id;
              """
            : """
              UPDATE public.cola_contingencia_fiscal
              SET estado = @est, ultimo_error = @err, actualizado_en = NOW()
              WHERE id = @id;
              """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("est", estado);
        cmd.Parameters.AddWithValue("err", error ?? "");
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
