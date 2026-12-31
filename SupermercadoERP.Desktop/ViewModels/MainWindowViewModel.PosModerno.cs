using System;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _mostrarDescuentoPos;
    [ObservableProperty] private bool _mostrarPagoMixtoPos;
    [ObservableProperty] private ProductoDto? _sugerenciaSeleccionadaPos;

    public bool EsMedioEfectivo => MedioPagoSeleccionado?.Nombre?.Contains("EFECTIVO", StringComparison.OrdinalIgnoreCase) == true;
    public bool EsMedioDebito => MedioPagoSeleccionado?.Nombre?.Contains("DEBITO", StringComparison.OrdinalIgnoreCase) == true
                                 || MedioPagoSeleccionado?.Nombre?.Contains("DÉBITO", StringComparison.OrdinalIgnoreCase) == true;
    public bool EsMedioCredito => MedioPagoSeleccionado?.Nombre?.Contains("CREDITO", StringComparison.OrdinalIgnoreCase) == true
                                  || MedioPagoSeleccionado?.Nombre?.Contains("CRÉDITO", StringComparison.OrdinalIgnoreCase) == true;
    public bool EsMedioQr => MedioPagoSeleccionado?.Nombre?.Contains("QR", StringComparison.OrdinalIgnoreCase) == true
                             || MedioPagoSeleccionado?.Nombre?.Contains("TRANSFER", StringComparison.OrdinalIgnoreCase) == true
                             || MedioPagoSeleccionado?.Nombre?.Contains("MERCADO", StringComparison.OrdinalIgnoreCase) == true;
    public bool EsMedioCtaCte => MedioPagoSeleccionado?.Id == 6
                                 || MedioPagoSeleccionado?.Nombre?.Contains("CUENTA", StringComparison.OrdinalIgnoreCase) == true
                                 || MedioPagoSeleccionado?.Nombre?.Contains("FIADO", StringComparison.OrdinalIgnoreCase) == true;

    public void MoverSeleccionSugerencia(int delta)
    {
        if (!MostrarSugerenciasPos || SugerenciasPos.Count == 0) return;

        var idx = SugerenciaSeleccionadaPos is not null
            ? SugerenciasPos.IndexOf(SugerenciaSeleccionadaPos)
            : -1;

        var nuevoIdx = idx < 0
            ? (delta > 0 ? 0 : SugerenciasPos.Count - 1)
            : (idx + delta + SugerenciasPos.Count) % SugerenciasPos.Count;

        SugerenciaSeleccionadaPos = SugerenciasPos[nuevoIdx];
    }

    public bool ConfirmarSugerenciaSeleccionada()
    {
        if (!MostrarSugerenciasPos || SugerenciasPos.Count == 0) return false;
        var prod = SugerenciaSeleccionadaPos ?? SugerenciasPos[0];
        if (prod is null) return false;

        SeleccionarSugerenciaPosCommand.Execute(prod);
        SugerenciaSeleccionadaPos = null;
        return true;
    }

    public void CerrarSugerenciasPos()
    {
        MostrarSugerenciasPos = false;
        SugerenciaSeleccionadaPos = null;
    }

    [RelayCommand]
    private void AlternarDescuentoPos() => MostrarDescuentoPos = !MostrarDescuentoPos;

    [RelayCommand]
    private void AlternarPagoMixtoPos()
    {
        MostrarPagoMixtoPos = !MostrarPagoMixtoPos;
        NotificarInteraccionGuia("SELECCIONAR_MEDIO_PAGO");
    }

    [RelayCommand]
    private void SeleccionarMedioPago(string? clave)
    {
        if (!ValidarPosEditable()) return;
        if (string.IsNullOrWhiteSpace(clave) || MediosPago.Count == 0) return;

        MedioPagoOpcion? match = clave.ToUpperInvariant() switch
        {
            "EFECTIVO" => MediosPago.FirstOrDefault(m => m.Nombre.Contains("EFECTIVO", StringComparison.OrdinalIgnoreCase)),
            "DEBITO" => MediosPago.FirstOrDefault(m => m.Nombre.Contains("DEBITO", StringComparison.OrdinalIgnoreCase) || m.Nombre.Contains("DÉBITO", StringComparison.OrdinalIgnoreCase)),
            "CREDITO" => MediosPago.FirstOrDefault(m => m.Nombre.Contains("CREDITO", StringComparison.OrdinalIgnoreCase) || m.Nombre.Contains("CRÉDITO", StringComparison.OrdinalIgnoreCase)),
            "QR" => MediosPago.FirstOrDefault(m => m.Nombre.Contains("QR", StringComparison.OrdinalIgnoreCase) || m.Nombre.Contains("TRANSFER", StringComparison.OrdinalIgnoreCase) || m.Nombre.Contains("MERCADO", StringComparison.OrdinalIgnoreCase)),
            "CTACTE" => MediosPago.FirstOrDefault(m => m.Id == 6 || m.Nombre.Contains("CUENTA", StringComparison.OrdinalIgnoreCase) || m.Nombre.Contains("FIADO", StringComparison.OrdinalIgnoreCase)),
            _ => MediosPago.FirstOrDefault(m => m.Nombre.Contains(clave, StringComparison.OrdinalIgnoreCase))
        };

        if (match is not null)
        {
            MedioPagoSeleccionado = match;
            NotificarInteraccionGuia("SELECCIONAR_MEDIO_PAGO");
        }
    }

    [RelayCommand]
    private void AplicarBilleteRapido(string? valor)
    {
        if (!ValidarPosEditable()) return;
        if (string.IsNullOrWhiteSpace(valor)) return;

        if (string.Equals(valor, "EXACTO", StringComparison.OrdinalIgnoreCase))
        {
            MontoRecibidoTexto = TotalVenta.ToString("0.##", CultureInfo.InvariantCulture);
            return;
        }

        MontoRecibidoTexto = valor;
    }

    [RelayCommand]
    private void BuscarItemRapido(string? termino)
    {
        if (!ValidarPosEditable()) return;
        if (string.IsNullOrWhiteSpace(termino)) return;
        NotificarInteraccionGuia("ENFOCAR_BUSCADOR");
        CodigoBarrasInput = termino;
    }
}
