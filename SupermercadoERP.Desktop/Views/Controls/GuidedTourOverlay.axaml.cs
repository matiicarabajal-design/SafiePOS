using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SupermercadoERP.Desktop.ViewModels;

namespace SupermercadoERP.Desktop.Views.Controls;

public partial class GuidedTourOverlay : UserControl
{
    private MainWindowViewModel? _vm;
    private Window? _hostWindow;
    private bool _recalcPending;

    public GuidedTourOverlay()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        SizeChanged += (_, _) => ProgramarRecalculo();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _hostWindow = this.FindAncestorOfType<Window>();
        if (_hostWindow is not null)
        {
            _hostWindow.SizeChanged += OnHostWindowSizeChanged;
        }
        ProgramarRecalculo();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_hostWindow is not null)
        {
            _hostWindow.SizeChanged -= OnHostWindowSizeChanged;
            _hostWindow = null;
        }
    }

    private void OnHostWindowSizeChanged(object? sender, SizeChangedEventArgs e) => ProgramarRecalculo();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.GuiaVisualActualizada -= OnGuiaVisualActualizada;

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
            _vm.GuiaVisualActualizada += OnGuiaVisualActualizada;

        ProgramarRecalculo();
    }

    private void OnGuiaVisualActualizada() => ProgramarRecalculo();

    public void ProgramarRecalculo()
    {
        if (_recalcPending) return;
        _recalcPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _recalcPending = false;
            ActualizarSpotlight();
        }, DispatcherPriority.Render);
    }

    private void ActualizarSpotlight()
    {
        if (_vm is null || !_vm.GuiaActiva || _hostWindow is null)
            return;

        var totalW = Bounds.Width > 0 ? Bounds.Width : _hostWindow.Bounds.Width;
        var totalH = Bounds.Height > 0 ? Bounds.Height : _hostWindow.Bounds.Height;
        if (totalW <= 0 || totalH <= 0)
            return;

        var fullRect = new Rect(0, 0, totalW, totalH);

        // Si el usuario ya completó la interacción y se abrió un panel modal, dejar ver
        // la pantalla abierta sin bloquearla y estacionar la tarjeta abajo a la derecha.
        if (_vm.GuiaTieneFeedback)
        {
            BackdropPath.Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x09, 0x0D, 0x16));
            BackdropPath.Data = new RectangleGeometry(fullRect);
            BackdropPath.IsHitTestVisible = false;
            SpotlightRing.IsVisible = false;
            ArrowBadge.IsVisible = false;

            TourCard.Measure(new Size(395, totalH));
            var cardW = Math.Max(395, TourCard.DesiredSize.Width);
            var cardH = Math.Max(180, TourCard.DesiredSize.Height);
            Canvas.SetLeft(TourCard, Math.Max(16, totalW - cardW - 22));
            Canvas.SetTop(TourCard, Math.Max(16, totalH - cardH - 22));
            return;
        }

        BackdropPath.Fill = new SolidColorBrush(Color.FromArgb(0xBA, 0x09, 0x0D, 0x16));
        BackdropPath.IsHitTestVisible = true;

        var target = ResolverControlObjetivo(_vm.GuiaTargetControlName, _vm.GuiaFallbackControlName);
        if (target is null || !target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
        {
            // Fallback limpio: tarjeta centrada sin romper nunca el tour
            BackdropPath.Data = new RectangleGeometry(fullRect);
            SpotlightRing.IsVisible = false;
            ArrowBadge.IsVisible = false;

            TourCard.Measure(new Size(395, totalH));
            var cw = Math.Max(395, TourCard.DesiredSize.Width);
            var ch = Math.Max(200, TourCard.DesiredSize.Height);
            Canvas.SetLeft(TourCard, Math.Max(16, (totalW - cw) / 2));
            Canvas.SetTop(TourCard, Math.Max(16, (totalH - ch) / 2));
            return;
        }

        var topLeft = target.TranslatePoint(new Point(0, 0), this);
        if (topLeft is null)
            return;

        const double pad = 6;
        var spotX = Math.Clamp(topLeft.Value.X - pad, 4, totalW - 12);
        var spotY = Math.Clamp(topLeft.Value.Y - pad, 4, totalH - 12);
        var spotW = Math.Min(target.Bounds.Width + pad * 2, totalW - spotX - 4);
        var spotH = Math.Min(target.Bounds.Height + pad * 2, totalH - spotY - 4);
        var spotRect = new Rect(spotX, spotY, spotW, spotH);

        // Recorte real (Exclude): el control queda 100% nítido y recibe clics directamente
        BackdropPath.Data = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(fullRect),
            new RectangleGeometry(spotRect, 10, 10));

        // Aro brillante alrededor del objetivo
        SpotlightRing.IsVisible = true;
        SpotlightRing.Width = spotW + 4;
        SpotlightRing.Height = spotH + 4;
        Canvas.SetLeft(SpotlightRing, spotX - 2);
        Canvas.SetTop(SpotlightRing, spotY - 2);

        // Calcular mejor lado para la tarjeta y la flecha titilante sin tapar el objetivo
        TourCard.Measure(new Size(395, totalH));
        var cardWidth = 395.0;
        var cardHeight = Math.Max(210.0, TourCard.DesiredSize.Height);

        const double margin = 16;
        const double gap = 46; // espacio para flecha + aire visual

        var spaceBelow = totalH - (spotRect.Bottom + gap + margin);
        var spaceAbove = spotRect.Top - (gap + margin);
        var spaceRight = totalW - (spotRect.Right + gap + margin);
        var spaceLeft = spotRect.Left - (gap + margin);

        double cardX, cardY;
        double arrowX, arrowY, arrowAngle;

        if (spaceBelow >= cardHeight)
        {
            // Tarjeta debajo -> flecha arriba de la tarjeta apuntando hacia ARRIBA (-90°)
            cardX = Math.Clamp(spotRect.Center.X - cardWidth / 2, margin, totalW - cardWidth - margin);
            cardY = spotRect.Bottom + gap;
            arrowX = Math.Clamp(spotRect.Center.X - 17, spotRect.Left + 4, spotRect.Right - 38);
            arrowY = spotRect.Bottom + 6;
            arrowAngle = -90;
        }
        else if (spaceAbove >= cardHeight)
        {
            // Tarjeta arriba -> flecha debajo de la tarjeta apuntando hacia ABAJO (90°)
            cardX = Math.Clamp(spotRect.Center.X - cardWidth / 2, margin, totalW - cardWidth - margin);
            cardY = spotRect.Top - gap - cardHeight;
            arrowX = Math.Clamp(spotRect.Center.X - 17, spotRect.Left + 4, spotRect.Right - 38);
            arrowY = spotRect.Top - 40;
            arrowAngle = 90;
        }
        else if (spaceRight >= cardWidth)
        {
            // Tarjeta a la derecha -> flecha apuntando hacia IZQUIERDA (180°)
            cardX = spotRect.Right + gap;
            cardY = Math.Clamp(spotRect.Center.Y - cardHeight / 2, margin, totalH - cardHeight - margin);
            arrowX = spotRect.Right + 6;
            arrowY = Math.Clamp(spotRect.Center.Y - 17, spotRect.Top + 4, spotRect.Bottom - 38);
            arrowAngle = 180;
        }
        else if (spaceLeft >= cardWidth)
        {
            // Tarjeta a la izquierda -> flecha apuntando hacia DERECHA (0°)
            cardX = spotRect.Left - gap - cardWidth;
            cardY = Math.Clamp(spotRect.Center.Y - cardHeight / 2, margin, totalH - cardHeight - margin);
            arrowX = spotRect.Left - 40;
            arrowY = Math.Clamp(spotRect.Center.Y - 17, spotRect.Top + 4, spotRect.Bottom - 38);
            arrowAngle = 0;
        }
        else
        {
            // Ventana muy pequeña o control grande (ej. carrito): estacionar al costado con más espacio
            cardX = spotRect.Center.X > totalW / 2 ? margin : totalW - cardWidth - margin;
            cardY = Math.Clamp(totalH - cardHeight - margin, margin, totalH - cardHeight - margin);
            arrowX = Math.Clamp(spotRect.Center.X - 17, margin, totalW - 50);
            arrowY = Math.Clamp(spotRect.Top - 40, margin, totalH - 50);
            arrowAngle = 90;
        }

        ArrowBadge.IsVisible = true;
        ArrowIcon.RenderTransform = new RotateTransform(arrowAngle);
        Canvas.SetLeft(ArrowBadge, Math.Clamp(arrowX, 8, totalW - 42));
        Canvas.SetTop(ArrowBadge, Math.Clamp(arrowY, 8, totalH - 42));

        Canvas.SetLeft(TourCard, Math.Clamp(cardX, margin, Math.Max(margin, totalW - cardWidth - margin)));
        Canvas.SetTop(TourCard, Math.Clamp(cardY, margin, Math.Max(margin, totalH - cardHeight - margin)));
    }

    private Control? ResolverControlObjetivo(string primaryName, string? fallbackName)
    {
        if (_hostWindow is null) return null;

        if (!string.IsNullOrWhiteSpace(primaryName))
        {
            var primary = _hostWindow.FindControl<Control>(primaryName);
            if (primary is not null && primary.IsEffectivelyVisible && primary.Bounds.Width > 0 && primary.Bounds.Height > 0)
                return primary;
        }

        if (!string.IsNullOrWhiteSpace(fallbackName))
        {
            var fallback = _hostWindow.FindControl<Control>(fallbackName);
            if (fallback is not null && fallback.IsEffectivelyVisible && fallback.Bounds.Width > 0 && fallback.Bounds.Height > 0)
                return fallback;
        }

        return null;
    }
}
