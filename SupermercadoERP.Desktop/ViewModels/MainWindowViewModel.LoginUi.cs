using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _mostrarPassword;

    public char LoginPasswordChar => MostrarPassword ? '\0' : '•';
    public string TextoTogglePassword => MostrarPassword ? "Ocultar" : "Ver";

    public string TerminalLoginTexto => string.IsNullOrWhiteSpace(_terminal?.Nombre)
        ? "Terminal: Caja 01"
        : $"Terminal: {_terminal.Nombre}";

    public string VersionSistemaTexto => "SafiePOS v1.0 • Edición Comercial";

    public string FechaHoyLoginTexto => DateTime.Now.ToString(
        "dddd, dd 'de' MMMM 'de' yyyy",
        new CultureInfo("es-AR"));

    partial void OnMostrarPasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(LoginPasswordChar));
        OnPropertyChanged(nameof(TextoTogglePassword));
    }

    [RelayCommand]
    private void AlternarMostrarPassword()
    {
        MostrarPassword = !MostrarPassword;
    }
}
