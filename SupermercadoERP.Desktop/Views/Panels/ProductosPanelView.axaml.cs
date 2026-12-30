using Avalonia.Controls;
using Avalonia.Input;
using SupermercadoERP.Desktop.ViewModels;

namespace SupermercadoERP.Desktop.Views.Panels;

public partial class ProductosPanelView : UserControl
{
    public ProductosPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.OnRecepcionGuardada = () =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        TxtRecCodigoBarras?.Focus();
                        TxtRecCodigoBarras?.SelectAll();
                    });
            }
        };
    }

    private void OnRecCodigoBarrasKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is MainWindowViewModel vm)
        {
            if (vm.BuscarCodigoRecepcionCommand.CanExecute(null))
                vm.BuscarCodigoRecepcionCommand.Execute(null);
            e.Handled = true;
        }
    }
}
