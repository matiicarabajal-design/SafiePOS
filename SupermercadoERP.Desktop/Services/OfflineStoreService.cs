using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SupermercadoERP.Application.Offline;

namespace SupermercadoERP.Desktop.Services;

public record SesionOfflineSnapshot(
    long UsuarioId,
    string Username,
    string Rol,
    long CajaIdAbierta,
    long SucursalId,
    short NumeroCaja,
    DateTimeOffset ExpiraEnUtc
)
{
    public bool EstaVigente => DateTimeOffset.UtcNow < ExpiraEnUtc && CajaIdAbierta > 0;
}

public record VentaOfflineEncolada(
    Guid IdempotencyKey,
    int SecuenciaLocal,
    string PayloadJson,
    decimal Total,
    string ResumenMedio,
    string Estado,
    long? VentaIdRemota,
    int Intentos,
    string? UltimoError,
    DateTimeOffset CreadoEnUtc
);

/// <summary>
/// Almacén local SQLite liviano por caja (%LOCALAPPDATA%\SupermercadoERP\offline-cache.db)
/// para caché delta de catálogo, snapshot de sesión/caja abierta y cola transaccional FIFO
/// de ventas cobradas durante cortes de red.
/// </summary>
public sealed class OfflineStoreService
{
    private readonly string _dbPath;
    private readonly string _connectionString;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public OfflineStoreService(string? rutaPersonalizada = null)
    {
        _dbPath = string.IsNullOrWhiteSpace(rutaPersonalizada)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SupermercadoERP",
                "offline-cache.db")
            : rutaPersonalizada;

        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InicializarEsquema();
    }

    public string RutaBaseDatos => _dbPath;

    private void InicializarEsquema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS sync_meta (
                clave TEXT PRIMARY KEY,
                valor TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS catalogo_cache (
                producto_id INTEGER PRIMARY KEY,
                codigo_barras TEXT NOT NULL,
                codigos_alternativos_json TEXT NOT NULL,
                descripcion TEXT NOT NULL,
                categoria_id INTEGER NULL,
                unidad_medida TEXT NOT NULL,
                precio_venta REAL NOT NULL,
                costo_unitario REAL NOT NULL,
                iva_porcentaje REAL NOT NULL,
                activo INTEGER NOT NULL,
                actualizado_en TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_cache_codigo ON catalogo_cache(codigo_barras);
            CREATE TABLE IF NOT EXISTS sesion_offline_cache (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                usuario_id INTEGER NOT NULL,
                username TEXT NOT NULL,
                rol TEXT NOT NULL,
                caja_id_abierta INTEGER NOT NULL,
                sucursal_id INTEGER NOT NULL,
                numero_caja INTEGER NOT NULL,
                expira_en_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS cola_ventas_offline (
                idempotency_key TEXT PRIMARY KEY,
                secuencia_local INTEGER NOT NULL,
                payload_json TEXT NOT NULL,
                total REAL NOT NULL,
                resumen_medio TEXT NOT NULL,
                estado TEXT NOT NULL,
                venta_id_remota INTEGER NULL,
                intentos INTEGER NOT NULL DEFAULT 0,
                ultimo_error TEXT NULL,
                creado_en_utc TEXT NOT NULL,
                sincronizado_en_utc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_cola_estado_seq ON cola_ventas_offline(estado, secuencia_local);
            """;
        cmd.ExecuteNonQuery();
    }

    public DateTimeOffset? ObtenerUltimaSyncCatalogoUtc()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT valor FROM sync_meta WHERE clave = 'ultima_sync_catalogo_utc';";
        var raw = cmd.ExecuteScalar() as string;
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt
            : null;
    }

    public int GuardarCatalogoDelta(SyncCatalogoResponseDto sync)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();

        if (!sync.EsDelta)
        {
            using var clearCmd = conn.CreateCommand();
            clearCmd.Transaction = tx;
            clearCmd.CommandText = "DELETE FROM catalogo_cache;";
            clearCmd.ExecuteNonQuery();
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO catalogo_cache
                (producto_id, codigo_barras, codigos_alternativos_json, descripcion, categoria_id,
                 unidad_medida, precio_venta, costo_unitario, iva_porcentaje, activo, actualizado_en)
            VALUES ($id, $cb, $alt, $desc, $cat, $um, $pv, $cu, $iva, $act, $upd)
            ON CONFLICT(producto_id) DO UPDATE SET
                codigo_barras = excluded.codigo_barras,
                codigos_alternativos_json = excluded.codigos_alternativos_json,
                descripcion = excluded.descripcion,
                categoria_id = excluded.categoria_id,
                unidad_medida = excluded.unidad_medida,
                precio_venta = excluded.precio_venta,
                costo_unitario = excluded.costo_unitario,
                iva_porcentaje = excluded.iva_porcentaje,
                activo = excluded.activo,
                actualizado_en = excluded.actualizado_en;
            """;

        var pId = cmd.CreateParameter(); pId.ParameterName = "$id"; cmd.Parameters.Add(pId);
        var pCb = cmd.CreateParameter(); pCb.ParameterName = "$cb"; cmd.Parameters.Add(pCb);
        var pAlt = cmd.CreateParameter(); pAlt.ParameterName = "$alt"; cmd.Parameters.Add(pAlt);
        var pDesc = cmd.CreateParameter(); pDesc.ParameterName = "$desc"; cmd.Parameters.Add(pDesc);
        var pCat = cmd.CreateParameter(); pCat.ParameterName = "$cat"; cmd.Parameters.Add(pCat);
        var pUm = cmd.CreateParameter(); pUm.ParameterName = "$um"; cmd.Parameters.Add(pUm);
        var pPv = cmd.CreateParameter(); pPv.ParameterName = "$pv"; cmd.Parameters.Add(pPv);
        var pCu = cmd.CreateParameter(); pCu.ParameterName = "$cu"; cmd.Parameters.Add(pCu);
        var pIva = cmd.CreateParameter(); pIva.ParameterName = "$iva"; cmd.Parameters.Add(pIva);
        var pAct = cmd.CreateParameter(); pAct.ParameterName = "$act"; cmd.Parameters.Add(pAct);
        var pUpd = cmd.CreateParameter(); pUpd.ParameterName = "$upd"; cmd.Parameters.Add(pUpd);

        foreach (var prod in sync.Productos)
        {
            pId.Value = prod.Id;
            pCb.Value = prod.CodigoBarras ?? string.Empty;
            pAlt.Value = JsonSerializer.Serialize(prod.CodigosAlternativos ?? [], JsonOpts);
            pDesc.Value = prod.Descripcion;
            pCat.Value = prod.CategoriaId.HasValue ? prod.CategoriaId.Value : DBNull.Value;
            pUm.Value = prod.UnidadMedida ?? "UN";
            pPv.Value = (double)prod.PrecioVenta;
            pCu.Value = (double)prod.CostoUnitario;
            pIva.Value = (double)prod.IvaPorcentaje;
            pAct.Value = prod.Activo ? 1 : 0;
            pUpd.Value = prod.ActualizadoEn.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            cmd.ExecuteNonQuery();
        }

        using var metaCmd = conn.CreateCommand();
        metaCmd.Transaction = tx;
        metaCmd.CommandText = """
            INSERT INTO sync_meta (clave, valor) VALUES ('ultima_sync_catalogo_utc', $v)
            ON CONFLICT(clave) DO UPDATE SET valor = excluded.valor;
            """;
        metaCmd.Parameters.AddWithValue("$v", sync.ServidorEn.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        metaCmd.ExecuteNonQuery();

        tx.Commit();
        return sync.Productos.Count;
    }

    public List<ProductoDto> CargarProductosDesdeCache()
    {
        var lista = new List<ProductoDto>();
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT producto_id, codigo_barras, descripcion, categoria_id, unidad_medida,
                   precio_venta, costo_unitario, iva_porcentaje, activo
            FROM catalogo_cache
            WHERE activo = 1
            ORDER BY descripcion;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            lista.Add(new ProductoDto(
                Id: r.GetInt64(0),
                CodigoBarras: r.GetString(1),
                Descripcion: r.GetString(2),
                CategoriaId: r.IsDBNull(3) ? 0L : r.GetInt64(3),
                UnidadMedida: r.GetString(4),
                PrecioVenta: Convert.ToDecimal(r.GetDouble(5)),
                PrecioCosto: Convert.ToDecimal(r.GetDouble(6)),
                IvaPorcentaje: Convert.ToDecimal(r.GetDouble(7)),
                Activo: r.GetInt32(8) == 1,
                StockMinimo: 0m));
        }
        return lista;
    }

    public ProductoDto? BuscarPorCodigoEnCache(string codigo)
    {
        var q = (codigo ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q)) return null;

        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT producto_id, codigo_barras, descripcion, categoria_id, unidad_medida,
                   precio_venta, costo_unitario, iva_porcentaje, activo
            FROM catalogo_cache
            WHERE activo = 1 AND (codigo_barras = $q OR codigos_alternativos_json LIKE $qLike)
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$q", q);
        cmd.Parameters.AddWithValue("$qLike", $"%\"{q}\"%");
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new ProductoDto(
            Id: r.GetInt64(0),
            CodigoBarras: r.GetString(1),
            Descripcion: r.GetString(2),
            CategoriaId: r.IsDBNull(3) ? 0L : r.GetInt64(3),
            UnidadMedida: r.GetString(4),
            PrecioVenta: Convert.ToDecimal(r.GetDouble(5)),
            PrecioCosto: Convert.ToDecimal(r.GetDouble(6)),
            IvaPorcentaje: Convert.ToDecimal(r.GetDouble(7)),
            Activo: r.GetInt32(8) == 1,
            StockMinimo: 0m);
    }

    public void GuardarSesionActiva(long usuarioId, string username, string rol, long cajaIdAbierta, long sucursalId, short numeroCaja, int horasValidez = 12)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sesion_offline_cache (id, usuario_id, username, rol, caja_id_abierta, sucursal_id, numero_caja, expira_en_utc)
            VALUES (1, $uid, $u, $r, $cid, $suc, $nc, $exp)
            ON CONFLICT(id) DO UPDATE SET
                usuario_id = excluded.usuario_id,
                username = excluded.username,
                rol = excluded.rol,
                caja_id_abierta = excluded.caja_id_abierta,
                sucursal_id = excluded.sucursal_id,
                numero_caja = excluded.numero_caja,
                expira_en_utc = excluded.expira_en_utc;
            """;
        cmd.Parameters.AddWithValue("$uid", usuarioId);
        cmd.Parameters.AddWithValue("$u", username ?? string.Empty);
        cmd.Parameters.AddWithValue("$r", rol ?? "CAJERO");
        cmd.Parameters.AddWithValue("$cid", cajaIdAbierta);
        cmd.Parameters.AddWithValue("$suc", sucursalId);
        cmd.Parameters.AddWithValue("$nc", numeroCaja);
        cmd.Parameters.AddWithValue("$exp", DateTimeOffset.UtcNow.AddHours(Math.Clamp(horasValidez, 1, 12)).ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    public SesionOfflineSnapshot? ObtenerSesionValida()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT usuario_id, username, rol, caja_id_abierta, sucursal_id, numero_caja, expira_en_utc FROM sesion_offline_cache WHERE id = 1;";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        var expRaw = r.GetString(6);
        if (!DateTimeOffset.TryParse(expRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var exp))
            return null;

        var snap = new SesionOfflineSnapshot(
            r.GetInt64(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt64(3),
            r.GetInt64(4),
            (short)r.GetInt32(5),
            exp);
        return snap.EstaVigente ? snap : null;
    }

    public void LimpiarSesion()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sesion_offline_cache;";
        cmd.ExecuteNonQuery();
    }

    public int EncolarVentaOffline(Guid idempotencyKey, SincronizarVentaOfflineRequestDto request, decimal total, string resumenMedio)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();

        int seq;
        using (var seqCmd = conn.CreateCommand())
        {
            seqCmd.Transaction = tx;
            seqCmd.CommandText = "SELECT COALESCE(MAX(secuencia_local), 0) + 1 FROM cola_ventas_offline;";
            seq = Convert.ToInt32(seqCmd.ExecuteScalar());
        }

        var reqConSeq = request with { SecuenciaLocal = seq };
        var json = JsonSerializer.Serialize(reqConSeq, JsonOpts);

        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO cola_ventas_offline
                    (idempotency_key, secuencia_local, payload_json, total, resumen_medio, estado, creado_en_utc)
                VALUES ($k, $seq, $json, $tot, $mp, 'PENDIENTE', $now);
                """;
            ins.Parameters.AddWithValue("$k", idempotencyKey.ToString("D"));
            ins.Parameters.AddWithValue("$seq", seq);
            ins.Parameters.AddWithValue("$json", json);
            ins.Parameters.AddWithValue("$tot", (double)total);
            ins.Parameters.AddWithValue("$mp", resumenMedio ?? "EFECTIVO");
            ins.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return seq;
    }

    public List<VentaOfflineEncolada> ObtenerPendientesFifo()
    {
        var res = new List<VentaOfflineEncolada>();
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT idempotency_key, secuencia_local, payload_json, total, resumen_medio,
                   estado, venta_id_remota, intentos, ultimo_error, creado_en_utc
            FROM cola_ventas_offline
            WHERE estado = 'PENDIENTE'
            ORDER BY secuencia_local ASC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            res.Add(new VentaOfflineEncolada(
                IdempotencyKey: Guid.Parse(r.GetString(0)),
                SecuenciaLocal: r.GetInt32(1),
                PayloadJson: r.GetString(2),
                Total: Convert.ToDecimal(r.GetDouble(3)),
                ResumenMedio: r.GetString(4),
                Estado: r.GetString(5),
                VentaIdRemota: r.IsDBNull(6) ? null : r.GetInt64(6),
                Intentos: r.GetInt32(7),
                UltimoError: r.IsDBNull(8) ? null : r.GetString(8),
                CreadoEnUtc: DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }
        return res;
    }

    public (int Pendientes, int Conflictos) ContarPendientesYConflictos()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COALESCE(SUM(CASE WHEN estado = 'PENDIENTE' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN estado = 'CONFLICTO' THEN 1 ELSE 0 END), 0)
            FROM cola_ventas_offline;
            """;
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt32(0), r.GetInt32(1)) : (0, 0);
    }

    public void MarcarSincronizada(Guid idempotencyKey, long? ventaIdRemota)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE cola_ventas_offline
            SET estado = 'SINCRONIZADA',
                venta_id_remota = $vid,
                ultimo_error = NULL,
                sincronizado_en_utc = $now
            WHERE idempotency_key = $k;
            """;
        cmd.Parameters.AddWithValue("$vid", ventaIdRemota.HasValue ? ventaIdRemota.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$k", idempotencyKey.ToString("D"));
        cmd.ExecuteNonQuery();
    }

    public void MarcarConflicto(Guid idempotencyKey, string motivo)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE cola_ventas_offline
            SET estado = 'CONFLICTO',
                intentos = intentos + 1,
                ultimo_error = $err
            WHERE idempotency_key = $k;
            """;
        cmd.Parameters.AddWithValue("$err", motivo ?? "Conflicto al sincronizar");
        cmd.Parameters.AddWithValue("$k", idempotencyKey.ToString("D"));
        cmd.ExecuteNonQuery();
    }

    public void RegistrarErrorIntento(Guid idempotencyKey, string error)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE cola_ventas_offline
            SET intentos = intentos + 1,
                ultimo_error = $err
            WHERE idempotency_key = $k;
            """;
        cmd.Parameters.AddWithValue("$err", error ?? "Error de red");
        cmd.Parameters.AddWithValue("$k", idempotencyKey.ToString("D"));
        cmd.ExecuteNonQuery();
    }
}
