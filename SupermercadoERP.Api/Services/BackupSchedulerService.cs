namespace SupermercadoERP.Api.Services;

public class BackupSchedulerService : BackgroundService
{
    private readonly BackupService _backups;
    private readonly ILogger<BackupSchedulerService> _logger;

    public BackupSchedulerService(BackupService backups, ILogger<BackupSchedulerService> logger)
    {
        _backups = backups;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Espera inicial para dejar que la API y PostgreSQL terminen de levantar
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        await EjecutarSiFaltaBackupHoyAsync();

        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await EjecutarSiFaltaBackupHoyAsync();
        }
    }

    private async Task EjecutarSiFaltaBackupHoyAsync()
    {
        try
        {
            var hoyLocal = DateTime.Today;
            var yaExisteHoy = _backups.ListarBackups()
                .Any(b => b.FechaUtc.ToLocalTime().Date == hoyLocal);

            if (yaExisteHoy) return;

            var (ok, archivo, msg) = await _backups.EjecutarBackupAsync(retenerUltimos: 14);
            if (ok)
                _logger.LogInformation("Backup automático diario generado: {Archivo} - {Msg}", archivo, msg);
            else
                _logger.LogWarning("No se pudo generar el backup automático diario: {Msg}", msg);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en BackupSchedulerService.");
        }
    }
}
