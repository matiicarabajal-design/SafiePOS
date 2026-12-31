using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private string _usernameGuiaActual = string.Empty;
    private IReadOnlyList<TourStep> _pasosGuia = Array.Empty<TourStep>();
    private TourRol _guiaRolActual = TourRol.Cajero;

    public event Action? GuiaVisualActualizada;

    [ObservableProperty]
    private bool _mostrarPanelGuia;

    [ObservableProperty]
    private bool _guiaActiva;

    [ObservableProperty]
    private int _guiaPasoIndice;

    [ObservableProperty]
    private string _guiaRolTexto = "CAJERO";

    [ObservableProperty]
    private string _guiaTitulo = string.Empty;

    [ObservableProperty]
    private string _guiaDescripcion = string.Empty;

    [ObservableProperty]
    private string _guiaProgresoTexto = string.Empty;

    [ObservableProperty]
    private double _guiaProgresoPorcentaje;

    [ObservableProperty]
    private bool _guiaEsInteractivo;

    [ObservableProperty]
    private bool _guiaEsperandoAccion;

    [ObservableProperty]
    private string _guiaPromptAccion = string.Empty;

    [ObservableProperty]
    private string _guiaFeedbackTexto = string.Empty;

    [ObservableProperty]
    private bool _guiaTieneFeedback;

    [ObservableProperty]
    private bool _guiaPuedeVolver;

    [ObservableProperty]
    private string _guiaTextoBotonSiguiente = "Siguiente →";

    [ObservableProperty]
    private string _guiaTargetControlName = string.Empty;

    [ObservableProperty]
    private string? _guiaFallbackControlName;

    public string TextoGuiaMiRol => EsAdmin
        ? "Repetir guía de Administrador (8 pasos)"
        : EsSupervisor
            ? "Repetir guía de Supervisor (8 pasos)"
            : "Repetir guía de Cajero (8 pasos)";

    public bool IntentarIniciarGuiaPrimerIngreso(string username, string rol)
    {
        _usernameGuiaActual = (username ?? string.Empty).Trim();
        OnPropertyChanged(nameof(TextoGuiaMiRol));

        if (HayCobroPendienteReintento)
            return false;

        if (GuidedTourService.HaCompletadoGuia(_usernameGuiaActual))
            return false;

        IniciarGuiaInterna(GuidedTourService.ResolverRol(rol));
        return true;
    }

    [RelayCommand]
    private void AbrirPanelGuia()
    {
        LimpiarMensaje();
        if (GuiaActiva)
            FinalizarGuiaInterna(marcarVista: false);
        CerrarTodosLosModales();
        OnPropertyChanged(nameof(TextoGuiaMiRol));
        MostrarPanelGuia = true;
    }

    [RelayCommand]
    private void CerrarPanelGuia()
    {
        MostrarPanelGuia = false;
    }

    [RelayCommand]
    private void IniciarGuiaPropia()
    {
        MostrarPanelGuia = false;
        var rol = EsAdmin ? TourRol.Admin : (EsSupervisor ? TourRol.Supervisor : TourRol.Cajero);
        IniciarGuiaInterna(rol);
    }

    [RelayCommand]
    private void IniciarGuiaRol(string? rolTexto)
    {
        MostrarPanelGuia = false;
        var rol = GuidedTourService.ResolverRol(rolTexto);
        if (!EsAdmin)
        {
            rol = EsSupervisor ? TourRol.Supervisor : TourRol.Cajero;
        }
        IniciarGuiaInterna(rol);
    }

    private void IniciarGuiaInterna(TourRol rol)
    {
        CerrarTodosLosModales();
        MostrarModalConsultaPrecio = false;
        MostrarPanelGuia = false;

        if (EsAdmin || EsSupervisor)
        {
            GuiaForzarVistaPos = rol == TourRol.Cajero;
            if (rol != TourRol.Cajero)
            {
                AdminEnVistaPos = false;
                if (EsAdmin)
                    MostrarPanelDashboard = true;
            }
        }

        _guiaRolActual = rol;
        _pasosGuia = GuidedTourService.ObtenerPasos(rol);
        GuiaRolTexto = GuidedTourService.NombreRolLegible(rol);
        GuiaPasoIndice = 0;
        GuiaActiva = _pasosGuia.Count > 0;
        AplicarPasoGuiaActual();
    }

    [RelayCommand]
    private void SiguientePasoGuia()
    {
        if (!GuiaActiva) return;

        if (GuiaPasoIndice + 1 >= _pasosGuia.Count)
        {
            FinalizarGuiaInterna(marcarVista: true);
            MostrarToast("¡Visita guiada completada!", "Podés repetirla cuando quieras desde el botón '? Guía'.", ToastTipo.Exito);
            return;
        }

        CerrarTodosLosModales();
        GuiaPasoIndice++;
        AplicarPasoGuiaActual();
    }

    [RelayCommand]
    private void PasoAnteriorGuia()
    {
        if (!GuiaActiva || GuiaPasoIndice <= 0) return;

        CerrarTodosLosModales();
        GuiaPasoIndice--;
        AplicarPasoGuiaActual();
    }

    [RelayCommand]
    private void SaltarGuia()
    {
        if (!GuiaActiva) return;
        FinalizarGuiaInterna(marcarVista: true);
        MostrarToast("Guía omitida", "Podés volver a abrirla en cualquier momento desde '? Guía'.", ToastTipo.Info);
    }

    public void NotificarInteraccionGuia(string accion)
    {
        if (!GuiaActiva || GuiaPasoIndice < 0 || GuiaPasoIndice >= _pasosGuia.Count)
            return;

        var paso = _pasosGuia[GuiaPasoIndice];
        if (!paso.EsInteractivo || !GuiaEsperandoAccion)
            return;

        if (!string.Equals(paso.AccionEsperada, accion, StringComparison.OrdinalIgnoreCase))
            return;

        GuiaEsperandoAccion = false;
        GuiaFeedbackTexto = string.IsNullOrWhiteSpace(paso.FeedbackAlCompletar)
            ? "¡Listo! Ya probaste esta función. Presioná 'Siguiente' para continuar."
            : paso.FeedbackAlCompletar;
        GuiaTieneFeedback = true;
        GuiaVisualActualizada?.Invoke();
    }

    private void AplicarPasoGuiaActual()
    {
        if (!GuiaActiva || _pasosGuia.Count == 0)
            return;

        var paso = _pasosGuia[GuiaPasoIndice];
        GuiaTitulo = paso.Titulo;
        GuiaDescripcion = paso.Descripcion;
        GuiaProgresoTexto = $"Paso {GuiaPasoIndice + 1} de {_pasosGuia.Count}";
        GuiaProgresoPorcentaje = ((GuiaPasoIndice + 1) * 100.0) / _pasosGuia.Count;
        GuiaEsInteractivo = paso.EsInteractivo;
        GuiaEsperandoAccion = paso.EsInteractivo;
        GuiaPromptAccion = paso.PromptAccion ?? "Tocá el control señalado para probarlo";
        GuiaFeedbackTexto = string.Empty;
        GuiaTieneFeedback = false;
        GuiaPuedeVolver = GuiaPasoIndice > 0;
        GuiaTextoBotonSiguiente = GuiaPasoIndice + 1 >= _pasosGuia.Count ? "¡Finalizar!" : "Siguiente →";
        GuiaTargetControlName = paso.TargetControlName;
        GuiaFallbackControlName = paso.FallbackControlName;

        GuiaVisualActualizada?.Invoke();
    }

    private void FinalizarGuiaInterna(bool marcarVista)
    {
        GuiaActiva = false;
        GuiaForzarVistaPos = false;
        GuiaEsperandoAccion = false;
        GuiaTieneFeedback = false;
        GuiaFeedbackTexto = string.Empty;
        CerrarTodosLosModales();

        if (marcarVista && !string.IsNullOrWhiteSpace(_usernameGuiaActual))
            GuidedTourService.MarcarCompletada(_usernameGuiaActual);

        GuiaVisualActualizada?.Invoke();
    }
}
