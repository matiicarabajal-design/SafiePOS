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
    public ObservableCollection<ChecklistProduccionItemDto> ChecklistProduccionItems { get; } = new();

    [ObservableProperty]
    private string _checklistProduccionResumenTexto = "Sin evaluar todavía.";

    [ObservableProperty]
    private int _checklistProduccionPorcentaje;

    [ObservableProperty]
    private bool _mostrarPanelMantenimiento;

    [ObservableProperty]
    private int _mantenimientoTabSeleccionado;

    public string TituloPanelMantenimiento => EsAdmin
        ? "Configuración, Backups y Diagnóstico"
        : "Mi PIN Personal de Supervisor";

    public string SubtituloPanelMantenimiento => EsAdmin
        ? "Respaldos, terminal de impresión, balanza, Mercado Pago y parámetros del local"
        : "Configurá tu PIN numérico único para autorizar operaciones sensibles en caja";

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
        MantenimientoTabSeleccionado = 0; // Operación de Piso
        MostrarPanelMantenimiento = true;
        NotificarInteraccionGuia("ABRIR_CONFIGURACION");
        await CargarMantenimientoAsync();
    }

    [RelayCommand]
    private void AbrirMiPinSupervisor()
    {
        if (!PuedeGestionOperativa) return;
        LimpiarMensaje();
        CerrarTodosLosModales();
        MensajePinSupervisor = string.Empty;
        MantenimientoTabSeleccionado = 3; // Seguridad y PIN
        MostrarPanelMantenimiento = true;
        NotificarInteraccionGuia("ABRIR_MI_PIN");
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
        await CargarConfiguracionOperativaAsync();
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

        await CargarChecklistProduccionAsync();
    }

    [RelayCommand]
    private async Task CargarChecklistProduccionAsync()
    {
        if (!EsAdmin) return;
        var res = await _api.ObtenerChecklistProduccionAsync();
        ChecklistProduccionItems.Clear();
        if (res is null)
        {
            ChecklistProduccionResumenTexto = "No se pudo consultar el estado de puesta en producción.";
            ChecklistProduccionPorcentaje = 0;
            return;
        }

        foreach (var it in res.Items)
            ChecklistProduccionItems.Add(it);

        ChecklistProduccionPorcentaje = res.Porcentaje;
        ChecklistProduccionResumenTexto = res.ListoParaProduccion
            ? $"¡Todo listo! {res.Listos} de {res.Total} controles en verde (100%)."
            : $"{res.Listos} de {res.Total} controles listos ({res.Porcentaje}%). Usá los botones 'Ir a resolver →' para dejar a punto lo que falte.";
    }

    [RelayCommand]
    private async Task ResolverItemChecklistAsync(ChecklistProduccionItemDto? item)
    {
        if (item is null || !EsAdmin) return;
        switch (item.AccionDestino)
        {
            case "OPERACION_PISO":
                MantenimientoTabSeleccionado = 0;
                break;
            case "TERMINAL":
                MantenimientoTabSeleccionado = 1;
                break;
            case "SEGURIDAD_PIN":
                MantenimientoTabSeleccionado = 3;
                break;
            case "BACKUPS":
                MantenimientoTabSeleccionado = 4;
                break;
            case "FISCAL":
                await AbrirPanelFiscalAsync();
                break;
            case "USUARIOS":
                await AbrirPanelUsuariosAsync();
                break;
            case "PRODUCTOS":
                await AbrirPanelProductosAsync();
                break;
        }
    }

    [RelayCommand]
    private void IrATabTerminalPerifericos()
    {
        if (!EsAdmin) return;
        MantenimientoTabSeleccionado = 1;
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

    [ObservableProperty] private BackupArchivoDto? _backupPendienteRestaurar;
    [ObservableProperty] private bool _mostrarConfirmacionRestaurarBackup;
    [ObservableProperty] private string _textoConfirmacionRestaurarBackup = string.Empty;

    [RelayCommand]
    private void SolicitarRestaurarBackup(BackupArchivoDto? backup)
    {
        if (backup is null || !EsAdmin) return;
        BackupPendienteRestaurar = backup;
        TextoConfirmacionRestaurarBackup = $"¿Restaurar '{backup.Nombre}'? Se generará un respaldo preventivo automático antes de sobrescribir la base actual.";
        MostrarConfirmacionRestaurarBackup = true;
    }

    [RelayCommand]
    private void CancelarRestaurarBackup()
    {
        BackupPendienteRestaurar = null;
        MostrarConfirmacionRestaurarBackup = false;
        TextoConfirmacionRestaurarBackup = string.Empty;
    }

    [RelayCommand]
    private async Task ConfirmarRestaurarBackupAsync()
    {
        if (BackupPendienteRestaurar is null || !EsAdmin) return;
        var nombre = BackupPendienteRestaurar.Nombre;
        MostrarConfirmacionRestaurarBackup = false;
        BackupPendienteRestaurar = null;
        MensajeMantenimiento = $"Restaurando '{nombre}' (creando respaldo preventivo primero)...";

        var (ok, mensaje) = await _api.RestaurarBackupAsync(nombre);
        MensajeMantenimiento = ok ? mensaje : $"Error al restaurar: {mensaje}";
        if (ok)
        {
            await CargarMantenimientoAsync();
            await CargarDashboardAsync();
        }
    }
}
