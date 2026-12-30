using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using SupermercadoERP.Api.Hosting;
using SupermercadoERP.Api.Migrations;

namespace SupermercadoERP.Api.Services;

public record BackupArchivoInfo(string Nombre, long TamanoBytes, DateTime FechaUtc, string? Sha256 = null);

public record BackupEstadoInfo(
    DateTimeOffset? UltimoBackupUtc,
    string? UltimoArchivo,
    bool UltimoBackupOk,
    string UltimoMensaje,
    bool CopiaExternaConfigurada,
    string? CarpetaExterna,
    bool? UltimaCopiaExternaOk,
    DateTimeOffset? UltimaCopiaExternaUtc,
    string? ErrorCopiaExterna
);

public class BackupService
{
    private readonly IConfiguration _config;
    private readonly string _carpetaBackups;
    private readonly SemaphoreSlim _opLock = new(1, 1);

    public BackupService(IConfiguration config)
    {
        _config = config;
        _carpetaBackups = ServerPaths.BackupsDir;
        Directory.CreateDirectory(_carpetaBackups);
    }

    public string CarpetaBackups => _carpetaBackups;
    private string RutaEstadoArchivo => Path.Combine(_carpetaBackups, "backup-status.json");

    public BackupEstadoInfo ObtenerEstado()
    {
        try
        {
            if (File.Exists(RutaEstadoArchivo))
            {
                var estado = JsonSerializer.Deserialize<BackupEstadoInfo>(File.ReadAllText(RutaEstadoArchivo));
                if (estado is not null) return estado;
            }
        }
        catch { }

        return new BackupEstadoInfo(null, null, false, "Aún no se ejecutó ningún backup.", false, null, null, null, null);
    }

    private void GuardarEstado(BackupEstadoInfo estado)
    {
        try
        {
            var tmp = RutaEstadoArchivo + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(estado, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, RutaEstadoArchivo, overwrite: true);
        }
        catch { }
    }

    public static string CalcularSha256Archivo(string ruta)
    {
        using var fs = File.OpenRead(ruta);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public List<BackupArchivoInfo> ListarBackups()
    {
        if (!Directory.Exists(_carpetaBackups))
            return new();

        return Directory.GetFiles(_carpetaBackups, "backup_*.sql")
            .Select(f => new FileInfo(f))
            .OrderByDescending(fi => fi.CreationTimeUtc)
            .Select(fi =>
            {
                var shaPath = fi.FullName + ".sha256";
                var sha = File.Exists(shaPath) ? File.ReadAllText(shaPath).Trim().Split(' ')[0] : null;
                return new BackupArchivoInfo(fi.Name, fi.Length, fi.CreationTimeUtc, sha);
            })
            .ToList();
    }

    public async Task<(bool Ok, string Archivo, string Mensaje)> EjecutarBackupAsync(int retenerUltimos = 14)
    {
        await _opLock.WaitAsync();
        try
        {
            return await EjecutarBackupCoreAsync(retenerUltimos);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private async Task<(bool Ok, string Archivo, string Mensaje)> EjecutarBackupCoreAsync(int retenerUltimos)
    {
        var connStr = _config.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Falta DefaultConnection.");
        var csb = new NpgsqlConnectionStringBuilder(connStr);

        var pgDump = ResolverPgDump();
        var nombre = $"backup_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}.sql";
        var rutaSalida = Path.Combine(_carpetaBackups, nombre);

        var psi = new ProcessStartInfo
        {
            FileName = pgDump,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-h"); psi.ArgumentList.Add(csb.Host ?? "localhost");
        psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(csb.Port.ToString());
        psi.ArgumentList.Add("-U"); psi.ArgumentList.Add(csb.Username ?? "postgres");
        psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(csb.Database ?? "supermercado_erp");
        psi.ArgumentList.Add("--no-owner");
        psi.ArgumentList.Add("--no-privileges");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add(rutaSalida);

        if (!string.IsNullOrEmpty(csb.Password))
            psi.Environment["PGPASSWORD"] = csb.Password;

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "", "No se pudo iniciar pg_dump.");

            var err = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            if (proc.ExitCode != 0 || !File.Exists(rutaSalida))
            {
                var msgFail = $"pg_dump falló ({proc.ExitCode}): {err.Trim()}";
                GuardarEstado(ObtenerEstado() with
                {
                    UltimoBackupUtc = DateTimeOffset.UtcNow,
                    UltimoBackupOk = false,
                    UltimoMensaje = msgFail
                });
                return (false, "", msgFail);
            }

            // Generar archivo de integridad .sha256 junto al dump
            var sha256 = CalcularSha256Archivo(rutaSalida);
            File.WriteAllText(rutaSalida + ".sha256", $"{sha256}  {nombre}{Environment.NewLine}");

            RotarBackups(retenerUltimos);
            var tamanoKb = new FileInfo(rutaSalida).Length / 1024.0;
            var replica = await ReplicarEnCarpetaExternaAsync(connStr, rutaSalida, nombre, retenerUltimos);
            var msgOk = $"Backup generado ({tamanoKb:N1} KB, SHA-256 verificado) en {rutaSalida}{replica.Nota}";

            var prev = ObtenerEstado();
            GuardarEstado(new BackupEstadoInfo(
                UltimoBackupUtc: DateTimeOffset.UtcNow,
                UltimoArchivo: nombre,
                UltimoBackupOk: true,
                UltimoMensaje: msgOk,
                CopiaExternaConfigurada: replica.Configurada,
                CarpetaExterna: replica.Carpeta,
                UltimaCopiaExternaOk: replica.Configurada ? replica.Ok : null,
                UltimaCopiaExternaUtc: replica.Ok ? DateTimeOffset.UtcNow : prev.UltimaCopiaExternaUtc,
                ErrorCopiaExterna: replica.Ok ? null : replica.Error
            ));

            return (true, nombre, msgOk);
        }
        catch (Exception ex)
        {
            var msgErr = $"Error al ejecutar pg_dump ({pgDump}): {ex.Message}";
            GuardarEstado(ObtenerEstado() with
            {
                UltimoBackupUtc = DateTimeOffset.UtcNow,
                UltimoBackupOk = false,
                UltimoMensaje = msgErr
            });
            return (false, "", msgErr);
        }
    }

    public (bool Valido, string Detalle) VerificarBackup(string nombreArchivo)
    {
        var seguro = Path.GetFileName(nombreArchivo);
        var ruta = Path.Combine(_carpetaBackups, seguro);
        return VerificarArchivoEnRuta(ruta);
    }

    public static (bool Valido, string Detalle) VerificarArchivoEnRuta(string ruta)
    {
        if (!File.Exists(ruta))
            return (false, "El archivo de backup no existe.");

        var info = new FileInfo(ruta);
        if (info.Length < 100)
            return (false, "El archivo está vacío o incompleto.");

        var primerasLineas = File.ReadLines(ruta).Take(20).ToList();
        var tieneCabecera = primerasLineas.Any(l => l.Contains("PostgreSQL database dump", StringComparison.OrdinalIgnoreCase));
        if (!tieneCabecera)
            return (false, "No se detectó la cabecera estándar de PostgreSQL dump.");

        var shaPath = ruta + ".sha256";
        if (File.Exists(shaPath))
        {
            var esperado = File.ReadAllText(shaPath).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            var actual = CalcularSha256Archivo(ruta);
            if (!string.Equals(esperado, actual, StringComparison.OrdinalIgnoreCase))
                return (false, "INTEGRIDAD COMPROMETIDA: el hash SHA-256 del archivo no coincide con el registrado al generarlo.");
            return (true, $"Archivo válido ({info.Length / 1024.0:N1} KB, cabecera PostgreSQL y SHA-256 verificados).");
        }

        return (true, $"Archivo válido ({info.Length / 1024.0:N1} KB, cabecera PostgreSQL verificada).");
    }

    private static async Task<(bool Configurada, string? Carpeta, bool Ok, string Nota, string? Error)> ReplicarEnCarpetaExternaAsync(
        string connStr, string rutaOrigen, string nombreArchivo, int retenerUltimos)
    {
        string? carpetaExterna = null;
        try
        {
            await using (var conn = new NpgsqlConnection(connStr))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand(
                    "SELECT backup_carpeta_externa FROM public.configuracion_operativa WHERE id = 1;", conn);
                var obj = await cmd.ExecuteScalarAsync();
                if (obj is string s && !string.IsNullOrWhiteSpace(s))
                    carpetaExterna = s.Trim();
            }

            if (string.IsNullOrWhiteSpace(carpetaExterna))
                return (false, null, false, " · Sin copia externa configurada (recomendado configurar NAS/disco externo/nube).", null);

            Directory.CreateDirectory(carpetaExterna);
            var destino = Path.Combine(carpetaExterna, nombreArchivo);
            File.Copy(rutaOrigen, destino, overwrite: true);

            var shaOrigen = rutaOrigen + ".sha256";
            if (File.Exists(shaOrigen))
                File.Copy(shaOrigen, destino + ".sha256", overwrite: true);

            // Verificar que la copia externa llegó íntegra antes de rotar copias viejas
            var (okVerif, detVerif) = VerificarArchivoEnRuta(destino);
            if (!okVerif)
                return (true, carpetaExterna, false, $" · ALERTA copia externa corrupta: {detVerif}", detVerif);

            var viejos = Directory.GetFiles(carpetaExterna, "backup_*.sql")
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.CreationTimeUtc)
                .Skip(Math.Max(1, retenerUltimos));
            foreach (var v in viejos)
            {
                try { v.Delete(); } catch { }
                try { if (File.Exists(v.FullName + ".sha256")) File.Delete(v.FullName + ".sha256"); } catch { }
            }

            return (true, carpetaExterna, true, $" · Copiado y verificado fuera del servidor ({carpetaExterna})", null);
        }
        catch (Exception ex)
        {
            return (true, carpetaExterna, false, $" · ALERTA copia externa fallida: {ex.Message}", ex.Message);
        }
    }

    private void RotarBackups(int retenerUltimos)
    {
        var archivos = Directory.GetFiles(_carpetaBackups, "backup_*.sql")
            .Select(f => new FileInfo(f))
            .OrderByDescending(fi => fi.CreationTimeUtc)
            .Skip(Math.Max(1, retenerUltimos));

        foreach (var viejo in archivos)
        {
            try { viejo.Delete(); } catch { }
            try { if (File.Exists(viejo.FullName + ".sha256")) File.Delete(viejo.FullName + ".sha256"); } catch { }
        }
    }

    public async Task<(bool Ok, string Mensaje)> RestaurarBackupAsync(string nombreArchivo)
    {
        await _opLock.WaitAsync();
        try
        {
            var seguro = Path.GetFileName(nombreArchivo);
            var ruta = Path.Combine(_carpetaBackups, seguro);
            var (valido, detalle) = VerificarBackup(seguro);
            if (!valido)
                return (false, $"No se puede restaurar: {detalle}");

            // 1. Respaldo preventivo automático antes de sobrescribir
            var (okPrev, archPrev, msgPrev) = await EjecutarBackupCoreAsync(retenerUltimos: 20);
            if (!okPrev)
                return (false, $"Se canceló la restauración porque falló el respaldo preventivo: {msgPrev}");

            var rutaPrev = Path.Combine(_carpetaBackups, archPrev);
            var connStr = _config.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Falta DefaultConnection.");
            var csb = new NpgsqlConnectionStringBuilder(connStr);

            // 2. Cerrar otras conexiones activas y preparar esquema limpio
            try
            {
                await PrepararEsquemaParaRestauracionAsync(connStr);
            }
            catch (Exception ex)
            {
                return (false, $"Error preparando la base para restaurar (respaldo preventivo: {archPrev}): {ex.Message}");
            }

            // 3. Ejecutar psql con el archivo .sql solicitado
            var (okPsql, errPsql) = await EjecutarPsqlArchivoAsync(csb, ruta);
            if (!okPsql)
            {
                // Rollback automático al respaldo preventivo para no dejar la base vacía/corrupta
                string notaRollback;
                try
                {
                    await PrepararEsquemaParaRestauracionAsync(connStr);
                    var (okRb, errRb) = await EjecutarPsqlArchivoAsync(csb, rutaPrev);
                    notaRollback = okRb
                        ? $"Se revirtió automáticamente al respaldo preventivo ({archPrev})."
                        : $"ATENCIÓN: también falló la reversión automática ({errRb}). Respaldo preventivo disponible en: {archPrev}.";
                }
                catch (Exception exRb)
                {
                    notaRollback = $"ATENCIÓN: error al revertir automáticamente ({exRb.Message}). Respaldo preventivo: {archPrev}.";
                }

                NpgsqlConnection.ClearAllPools();
                return (false, $"Falló la restauración de '{seguro}': {errPsql}. {notaRollback}");
            }

            // 4. Limpiar pools y correr migraciones pendientes (por si se restauró un backup de una versión anterior)
            NpgsqlConnection.ClearAllPools();
            try
            {
                await DatabaseMigrator.RunAsync(connStr);
            }
            catch (Exception exMig)
            {
                return (false, $"Backup '{seguro}' restaurado, pero falló la actualización de migraciones: {exMig.Message}. Respaldo preventivo: {archPrev}.");
            }

            return (true, $"Backup '{seguro}' restaurado y migrado correctamente. Respaldo preventivo previo: {archPrev}.");
        }
        finally
        {
            _opLock.Release();
        }
    }

    private static async Task PrepararEsquemaParaRestauracionAsync(string connStr)
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync();

        // Terminar otras sesiones conectadas a la misma BD para evitar bloqueos al recrear el esquema
        const string sqlTerminate = """
            SELECT pg_terminate_backend(pid)
            FROM pg_stat_activity
            WHERE datname = current_database()
              AND pid <> pg_backend_pid();
            """;
        await using (var cmdTerm = new NpgsqlCommand(sqlTerminate, conn))
            await cmdTerm.ExecuteNonQueryAsync();

        await using var cmdDrop = new NpgsqlCommand("DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;", conn);
        await cmdDrop.ExecuteNonQueryAsync();
    }

    private static async Task<(bool Ok, string Error)> EjecutarPsqlArchivoAsync(NpgsqlConnectionStringBuilder csb, string rutaSql)
    {
        var psql = ResolverPsql();
        var psi = new ProcessStartInfo
        {
            FileName = psql,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-h"); psi.ArgumentList.Add(csb.Host ?? "localhost");
        psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(csb.Port.ToString());
        psi.ArgumentList.Add("-U"); psi.ArgumentList.Add(csb.Username ?? "postgres");
        psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(csb.Database ?? "supermercado_erp");
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("ON_ERROR_STOP=1");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add(rutaSql);

        if (!string.IsNullOrEmpty(csb.Password))
            psi.Environment["PGPASSWORD"] = csb.Password;

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "No se pudo iniciar psql.");

            var err = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            return proc.ExitCode == 0
                ? (true, "")
                : (false, $"psql falló ({proc.ExitCode}): {err.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, $"Error al ejecutar psql ({psql}): {ex.Message}");
        }
    }

    private static string ResolverPsql()
    {
        string[] candidatos =
        [
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin", "psql.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "pgsql", "bin", "psql.exe"))
        ];
        foreach (var ruta in candidatos)
        {
            if (File.Exists(ruta)) return ruta;
        }
        return OperatingSystem.IsWindows() ? "psql.exe" : "psql";
    }

    private static string ResolverPgDump()
    {
        string[] candidatos =
        [
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin", "pg_dump.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "pgsql", "bin", "pg_dump.exe"))
        ];
        foreach (var ruta in candidatos)
        {
            if (File.Exists(ruta)) return ruta;
        }
        return OperatingSystem.IsWindows() ? "pg_dump.exe" : "pg_dump";
    }
}
