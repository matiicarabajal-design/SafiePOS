using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;
using SupermercadoERP.Api.Migrations;
using Xunit;

namespace SupermercadoERP.Tests.Integration;

/// <summary>
/// Levanta un cluster PostgreSQL real y efímero en /tmp (o usa TEST_PG_CONNSTR si está definido),
/// aplica schema.sql + DatabaseMigrator.RunAsync y destruye el cluster al finalizar la suite.
/// </summary>
public sealed class PostgresTestDatabase : IAsyncLifetime
{
    private string? _pgDataDir;
    private string? _pgSocketDir;
    private string? _pgLogFile;
    private int _port;
    private bool _esExterno;

    public string ConnectionString { get; private set; } = string.Empty;
    public int Port => _port;

    public async Task InitializeAsync()
    {
        var externa = Environment.GetEnvironmentVariable("TEST_PG_CONNSTR");
        if (!string.IsNullOrWhiteSpace(externa))
        {
            _esExterno = true;
            ConnectionString = externa;
            await DatabaseMigrator.RunAsync(ConnectionString);
            return;
        }

        _port = ObtenerPuertoLibre();
        var root = Path.Combine(Path.GetTempPath(), $"safiepos_pgtest_{Guid.NewGuid():N}");
        _pgDataDir = Path.Combine(root, "data");
        _pgSocketDir = Path.Combine(root, "sock");
        _pgLogFile = Path.Combine(root, "pg.log");
        Directory.CreateDirectory(_pgDataDir);
        Directory.CreateDirectory(_pgSocketDir);

        var pwFile = Path.Combine(root, "pw.txt");
        await File.WriteAllTextAsync(pwFile, "test_pg_pwd_2026");

        Ejecutar("initdb", $"-D \"{_pgDataDir}\" -U postgres -A scram-sha-256 --pwfile=\"{pwFile}\" -E UTF8 --locale=C");
        File.Delete(pwFile);

        var startArgs = $"-D \"{_pgDataDir}\" -l \"{_pgLogFile}\" -o \"-h 127.0.0.1 -p {_port} -k {_pgSocketDir}\" start";
        Ejecutar("pg_ctl", startArgs);

        ConnectionString = $"Host=127.0.0.1;Port={_port};Database=supermercado_erp;Username=postgres;Password=test_pg_pwd_2026;MaxPoolSize=60";

        // Crear base supermercado_erp
        var adminCs = $"Host=127.0.0.1;Port={_port};Database=postgres;Username=postgres;Password=test_pg_pwd_2026";
        await using (var conn = new NpgsqlConnection(adminCs))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("CREATE DATABASE supermercado_erp;", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        // Aplicar installer/schema.sql limpio (compatible PG 16/17/18)
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var schemaPath = Path.Combine(repoRoot, "installer", "schema.sql");
        var cleanSchema = Path.Combine(root, "schema_clean.sql");
        var lines = (await File.ReadAllLinesAsync(schemaPath))
            .Where(l => !l.StartsWith("SET transaction_timeout", StringComparison.Ordinal)
                        && !l.StartsWith("\\restrict ", StringComparison.Ordinal)
                        && !l.StartsWith("\\unrestrict ", StringComparison.Ordinal));
        await File.WriteAllLinesAsync(cleanSchema, lines);

        Ejecutar("psql", $"-h 127.0.0.1 -p {_port} -U postgres -d supermercado_erp -v ON_ERROR_STOP=1 -f \"{cleanSchema}\"",
            pgPassword: "test_pg_pwd_2026");

        // Ejecutar todas las migraciones automáticas reales
        await DatabaseMigrator.RunAsync(ConnectionString);
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_esExterno || string.IsNullOrWhiteSpace(_pgDataDir))
            return;

        try
        {
            Ejecutar("pg_ctl", $"-D \"{_pgDataDir}\" -m immediate stop", ignorarError: true);
        }
        catch { }

        try
        {
            var root = Path.GetDirectoryName(_pgDataDir);
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch { }
    }

    private static int ObtenerPuertoLibre()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void Ejecutar(string fileName, string arguments, string? pgPassword = null, bool ignorarError = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!string.IsNullOrEmpty(pgPassword))
            psi.Environment["PGPASSWORD"] = pgPassword;

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"No se pudo iniciar {fileName}.");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30_000);

        if (!ignorarError && proc.ExitCode != 0)
            throw new InvalidOperationException($"{fileName} falló ({proc.ExitCode}): {stderr}\n{stdout}");
    }
}
