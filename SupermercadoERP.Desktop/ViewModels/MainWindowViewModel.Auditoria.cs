using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public record FiltroAuditoriaOpcion(string Codigo, string Titulo);

public partial class MainWindowViewModel
{
    public ObservableCollection<AuditoriaEventoDto> EventosAuditoria { get; } = new();

    public ObservableCollection<FiltroAuditoriaOpcion> FiltrosAuditoria { get; } = new()
    {
        new("ANTIFRAUDE", "Todos los eventos antifraude"),
        new("", "Toda la auditoría (incluye logins)"),
        new("QUITAR_ITEM_CARRITO", "Ítems quitados del carrito"),
        new("VACIAR_CARRITO", "Carritos vaciados"),
        new("ABRIR_CAJON_MANUAL", "Aperturas manuales de cajón"),
        new("AUTORIZACION_SUPERVISOR", "Autorizaciones por PIN (Supervisor)"),
        new("PIN_SUPERVISOR_FALLIDO", "Intentos de PIN fallidos"),
        new("ANULAR_VENTA", "Ventas anuladas"),
        new("DEVOLUCION_VENTA", "Devoluciones / Reintegros"),
        new("DIFERENCIA_ARQUEO_CAJA", "Diferencias de arqueo al cerrar caja"),
        new("EGRESO_CAJA_MANUAL", "Egresos manuales de caja"),
        new("DESCUENTO_ALTO_VENTA", "Descuentos > 10% en venta"),
        new("BAJA_PRECIO_PRODUCTO", "Bajas manuales de precio"),
        new("AJUSTE_STOCK_NEGATIVO", "Ajustes de stock negativo / Mermas"),
        new("AJUSTE_CREDITO_CLIENTE", "Ajustes de crédito en Cuenta Corriente"),
        new("VENTA_STOCK_NEGATIVO", "Ventas sin stock"),
        new("LOGIN_FALLIDO", "Logins fallidos"),
        new("LOGIN_BLOQUEADO", "Cuentas bloqueadas")
    };

    [ObservableProperty]
    private bool _mostrarPanelAuditoria;

    [ObservableProperty]
    private FiltroAuditoriaOpcion _filtroAuditoriaSeleccionado = new("ANTIFRAUDE", "Todos los eventos antifraude");

    [ObservableProperty]
    private string _auditoriaBusquedaTexto = string.Empty;

    [ObservableProperty]
    private string _auditoriaResumenTexto = "0 evento(s)";

    partial void OnFiltroAuditoriaSeleccionadoChanged(FiltroAuditoriaOpcion value)
    {
        if (MostrarPanelAuditoria)
            _ = CargarAuditoriaAsync();
    }

    [RelayCommand]
    private async Task AbrirPanelAuditoriaAsync(string? accionFiltro = null)
    {
        if (!EsAdmin) return;
        LimpiarMensaje();
        CerrarTodosLosModales();

        var codigo = accionFiltro ?? "ANTIFRAUDE";
        var match = FiltrosAuditoria.FirstOrDefault(f => string.Equals(f.Codigo, codigo, StringComparison.OrdinalIgnoreCase))
                    ?? FiltrosAuditoria[0];
        FiltroAuditoriaSeleccionado = match;

        AuditoriaBusquedaTexto = string.Empty;
        MostrarPanelAuditoria = true;
        await CargarAuditoriaAsync();
    }

    [RelayCommand]
    private void CerrarPanelAuditoria()
    {
        MostrarPanelAuditoria = false;
    }

    [RelayCommand]
    private async Task CargarAuditoriaAsync()
    {
        if (!EsAdmin) return;
        var accion = FiltroAuditoriaSeleccionado?.Codigo;
        var lista = await _api.ListarAuditoriaAsync(
            limite: 200,
            accion: string.IsNullOrWhiteSpace(accion) ? null : accion,
            buscar: string.IsNullOrWhiteSpace(AuditoriaBusquedaTexto) ? null : AuditoriaBusquedaTexto.Trim());

        EventosAuditoria.Clear();
        foreach (var ev in lista)
            EventosAuditoria.Add(ev);

        AuditoriaResumenTexto = $"{EventosAuditoria.Count} evento(s) mostrado(s) · Filtro: {FiltroAuditoriaSeleccionado?.Titulo}";
    }

    [RelayCommand]
    private void ExportarAuditoriaCsv()
    {
        if (!EsAdmin || EventosAuditoria.Count == 0)
        {
            MostrarToast("Exportar Auditoría", "No hay eventos para exportar con el filtro actual.", ToastTipo.Info);
            return;
        }

        try
        {
            var carpeta = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(carpeta) || !System.IO.Directory.Exists(carpeta))
                carpeta = AppContext.BaseDirectory;

            var ruta = System.IO.Path.Combine(carpeta, $"auditoria_safiepos_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Fecha;Operacion;AccionCodigo;Usuario;TerminalOIp;Detalle");

            static string Esc(string? s)
            {
                var t = (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
                return t.Contains(';') || t.Contains('"') ? $"\"{t.Replace("\"", "\"\"")}\"" : t;
            }

            foreach (var ev in EventosAuditoria)
            {
                sb.AppendLine($"{Esc(ev.FechaTexto)};{Esc(ev.AccionLegible)};{Esc(ev.Accion)};{Esc(ev.Usuario)};{Esc(ev.TerminalOIpTexto)};{Esc(ev.Detalle)}");
            }

            System.IO.File.WriteAllText(ruta, sb.ToString(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            AuditoriaResumenTexto = $"CSV exportado ({EventosAuditoria.Count} filas): {ruta}";
            MostrarToast("Auditoría exportada", $"Guardado en {System.IO.Path.GetFileName(ruta)}", ToastTipo.Exito);
        }
        catch (Exception ex)
        {
            MostrarToast("Error al exportar CSV", ex.Message, ToastTipo.Error);
        }
    }
}
