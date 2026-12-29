using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;

namespace SupermercadoERP.Desktop.ViewModels;

public enum ToastTipo
{
    Info,
    Exito,
    Advertencia,
    Error
}

public record ToastItem(
    Guid Id,
    string Titulo,
    string Mensaje,
    string FondoHex,
    string BordeHex,
    string AcentoHex
);

public partial class MainWindowViewModel
{
    public ObservableCollection<ToastItem> Toasts { get; } = new();

    public void MostrarToast(string titulo, string mensaje, ToastTipo tipo = ToastTipo.Info, int duracionMs = 4000)
    {
        var (fondo, borde, acento) = tipo switch
        {
            ToastTipo.Exito => ("#EE0F291E", "#10B981", "#34D399"),
            ToastTipo.Advertencia => ("#EE2B1F0B", "#F59E0B", "#FBBF24"),
            ToastTipo.Error => ("#EE2C1014", "#EF4444", "#F87171"),
            _ => ("#EE111E2E", "#3B82F6", "#60A5FA")
        };

        var item = new ToastItem(Guid.NewGuid(), titulo, mensaje, fondo, borde, acento);

        Dispatcher.UIThread.Post(() =>
        {
            while (Toasts.Count >= 4)
                Toasts.RemoveAt(0);
            Toasts.Add(item);
        });

        _ = Task.Run(async () =>
        {
            await Task.Delay(duracionMs);
            Dispatcher.UIThread.Post(() =>
            {
                var actual = Toasts.FirstOrDefault(t => t.Id == item.Id);
                if (actual is not null)
                    Toasts.Remove(actual);
            });
        });
    }

    [RelayCommand]
    private void CerrarToast(Guid id)
    {
        var actual = Toasts.FirstOrDefault(t => t.Id == id);
        if (actual is not null)
            Toasts.Remove(actual);
    }
}
