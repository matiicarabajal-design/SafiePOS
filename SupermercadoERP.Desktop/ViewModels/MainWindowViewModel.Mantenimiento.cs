using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<BackupArchivoDto> Backups { get; } = new();

    [ObservableProperty]
    private bool _mostrarPanelMantenimiento;

    [ObservableProperty]
    private string _carpetaBackupsTexto = "-";

    [ObservableProperty]
    private string _mensajeMantenimiento = string.Empty;

    [ObservableProperty]
    private string _diagnosticoResumenTexto = "Cargando diagnóstico...";

    [ObservableProperty]
    private string _ultimosLogsTexto = string.Empty;

    [RelayCommand]
    private async Task AbrirPanelMantenimientoAsync()
    {
        if (!EsAdmin) return;
        LimpiarMensaje();
        CerrarTodosLosModales();
        MostrarPanelMantenimiento = true;
        await CargarMantenimientoAsync();
    }

    [RelayCommand]
    private void CerrarPanelMantenimiento()
    {
        MostrarPanelMantenimiento = false;
    }

    [RelayCommand]
    private async Task CargarMantenimientoAsync()
    {
        if (!EsAdmin) return;
        MensajeMantenimiento = string.Empty;

        var lista = await _api.ObtenerBackupsAsync();
        if (lista is not null)
        {
            CarpetaBackupsTexto = lista.Carpeta;
            Backups.Clear();
            foreach (var b in lista.Archivos)
                Backups.Add(b);
        }

        var diag = await _api.ObtenerDiagnosticoAsync();
        if (diag is not null)
        {
            DiagnosticoResumenTexto =
                $"Servidor: {diag.FechaServidor:dd/MM/yyyy HH:mm:ss}  |  SO: {diag.SistemaOperativo}  |  .NET: {diag.DotnetVersion}\n" +
                $"PostgreSQL: {diag.PostgresVersion}\n" +
                $"Ventas registradas: {diag.TotalVentas:N0}  |  Productos: {diag.TotalProductos:N0}  |  Backups guardados: {diag.CantidadBackups}\n" +
                $"Logs: {diag.CarpetaLogs}";
            UltimosLogsTexto = diag.UltimosLogs.Count > 0
                ? string.Join(Environment.NewLine, diag.UltimosLogs)
                : "(Sin registros de log recientes)";
        }
    }

    [RelayCommand]
    private async Task CrearBackupManualAsync()
    {
        MensajeMantenimiento = "Generando backup de PostgreSQL...";
        var (ok, mensaje) = await _api.CrearBackupAsync();
        MensajeMantenimiento = ok ? mensaje : $"Error: {mensaje}";
        if (ok)
            await CargarMantenimientoAsync();
    }

    [RelayCommand]
    private async Task VerificarBackupAsync(BackupArchivoDto? backup)
    {
        if (backup is null) return;
        var (valido, detalle) = await _api.VerificarBackupAsync(backup.Nombre);
        MensajeMantenimiento = valido
            ? $"OK ({backup.Nombre}): {detalle}"
            : $"FALLO ({backup.Nombre}): {detalle}";
    }
}
