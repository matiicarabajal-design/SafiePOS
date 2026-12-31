using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SupermercadoERP.Desktop.ViewModels;

namespace SupermercadoERP.Desktop.Views.Panels;

public partial class FiscalPanelView : UserControl
{
    public FiscalPanelView()
    {
        InitializeComponent();
    }

    private async void OnExaminarPfxClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Seleccionar certificado digital ARCA / AFIP (.pfx / .p12)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Certificados PKCS#12 (*.pfx, *.p12)") { Patterns = ["*.pfx", "*.p12"] },
                FilePickerFileTypes.All
            ]
        });

        var elegido = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrWhiteSpace(elegido) && DataContext is MainWindowViewModel vm)
            vm.FiscalCertificadoPfxPath = elegido;
    }
}
