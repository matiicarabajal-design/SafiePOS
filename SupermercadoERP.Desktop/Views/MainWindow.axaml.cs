using Avalonia.Controls;
using Avalonia.Input;
using SupermercadoERP.Desktop.ViewModels;

namespace SupermercadoERP.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2)
        {
            var txt = this.FindControl<TextBox>("TxtBuscarPos");
            if (txt is not null && txt.IsVisible)
            {
                txt.Focus();
                txt.SelectAll();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F3 && DataContext is MainWindowViewModel vmPrecio && vmPrecio.EstaAutenticado)
        {
            vmPrecio.AbrirConsultaPrecioCommand.Execute(null);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var txt = this.FindControl<TextBox>("TxtConsultaPrecio");
                txt?.Focus();
                txt?.SelectAll();
            });
            e.Handled = true;
        }
        else if (e.Key == Key.F6 && DataContext is MainWindowViewModel vmEspera && vmEspera.EstaAutenticado)
        {
            vmEspera.SuspenderVentaCommand.Execute(null);
            e.Handled = true;
        }
        else if ((e.Key == Key.F4 || e.Key == Key.F8) && DataContext is MainWindowViewModel vmCobrar && vmCobrar.EstaAutenticado)
        {
            if (vmCobrar.CobrarCommand.CanExecute(null))
                vmCobrar.CobrarCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F9 && DataContext is MainWindowViewModel vmCajon && vmCajon.EstaAutenticado)
        {
            if (vmCajon.AbrirCajonDineroCommand.CanExecute(null))
                vmCajon.AbrirCajonDineroCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F10 && DataContext is MainWindowViewModel vmPrint && vmPrint.EstaAutenticado)
        {
            if (vmPrint.ImprimirTicketTermicoSeleccionadoCommand.CanExecute(null))
                vmPrint.ImprimirTicketTermicoSeleccionadoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is MainWindowViewModel vmEsc)
        {
            if (vmEsc.GuiaActiva)
            {
                vmEsc.SaltarGuiaCommand.Execute(null);
            }
            else
            {
                vmEsc.CerrarModalesCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private void OnBuscarPosKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.MostrarSugerenciasPos)
            return;

        if (e.Key == Key.Down)
        {
            vm.MoverSeleccionSugerencia(1);
            var lst = this.FindControl<ListBox>("LstSugerenciasPos");
            if (lst is not null && vm.SugerenciaSeleccionadaPos is not null)
                lst.ScrollIntoView(vm.SugerenciaSeleccionadaPos);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            vm.MoverSeleccionSugerencia(-1);
            var lst = this.FindControl<ListBox>("LstSugerenciasPos");
            if (lst is not null && vm.SugerenciaSeleccionadaPos is not null)
                lst.ScrollIntoView(vm.SugerenciaSeleccionadaPos);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (vm.ConfirmarSugerenciaSeleccionada())
            {
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            vm.CerrarSugerenciasPos();
            e.Handled = true;
        }
    }

    private void OnBuscarPosGotFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.NotificarInteraccionGuia("ENFOCAR_BUSCADOR");
    }

    private void OnConsultaPrecioKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is MainWindowViewModel vm)
        {
            vm.BuscarConsultaPrecioCommand.Execute(null);
            e.Handled = true;
        }
    }
}
