namespace SupermercadoERP.Api.Hosting;

/// <summary>
/// Resuelve las rutas persistentes del servidor (configuración, llaves DP, logs y backups).
/// En modo servicio de Windows utiliza %ProgramData%\SupermercadoERP; en modo usuario/dev
/// mantiene %APPDATA% / %LOCALAPPDATA% para compatibilidad hacia atrás.
/// </summary>
public static class ServerPaths
{
    private static bool _esServicio;

    public static void Initialize(bool esServicio)
    {
        _esServicio = esServicio;
    }

    public static bool EsModoServicio => _esServicio;

    public static string ConfigDir
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("SUPERMERCADO_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom))
                return custom.Trim();

            var root = _esServicio
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            return Path.Combine(root, "SupermercadoERP");
        }
    }

    public static string ServerConfigFile => Path.Combine(ConfigDir, "server.json");
    public static string DataProtectionKeysDir => Path.Combine(ConfigDir, "dp-keys");

    public static string LogsDir
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("SUPERMERCADO_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom) || _esServicio)
                return Path.Combine(ConfigDir, "logs");

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SupermercadoERP", "logs");
        }
    }

    public static string BackupsDir
    {
        get
        {
            var customBackups = Environment.GetEnvironmentVariable("SUPERMERCADO_BACKUP_DIR");
            if (!string.IsNullOrWhiteSpace(customBackups))
                return customBackups.Trim();

            var custom = Environment.GetEnvironmentVariable("SUPERMERCADO_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom) || _esServicio)
                return Path.Combine(ConfigDir, "backups");

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SupermercadoERP", "backups");
        }
    }
}
