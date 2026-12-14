using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MindWheel.ViewModels.Layout;
using Windows.Foundation;

namespace MindWheel.App.Controls;

/// <summary>
/// A session's conversation, its input and a docked panel ("Waiting on you"), placed by <see cref="DockedPanelMath"/>.
/// Children in order: the conversation, the input, the panel, the <see cref="SplitHandle"/> between panel and
/// conversation. A collapsed panel takes no room. At the top or bottom the panel runs the whole width and shrinks to
/// its content up to <see cref="PanelHeight"/>; on the right side it is <see cref="PanelWidth"/> wide and the whole
/// height, beside the conversation and the input. Dragging the handle sets the size, dropping the panel's
/// <see cref="PanelGrip"/> sets <see cref="Dock"/>; nothing floats over the content.
/// </summary>
public sealed class DockedSessionLayout : Panel
{
    public static readonly DependencyProperty DockProperty =
        DependencyProperty.Register(nameof(Dock), typeof(PanelDock), typeof(DockedSessionLayout), new PropertyMetadata(PanelDocks.Standard, Changed));

    public static readonly DependencyProperty ShownDockProperty =
        DependencyProperty.Register(nameof(ShownDock), typeof(PanelDock), typeof(DockedSessionLayout), new PropertyMetadata(PanelDocks.Standard));

    public static readonly DependencyProperty PanelHeightProperty =
        DependencyProperty.Register(nameof(PanelHeight), typeof(double), typeof(DockedSessionLayout), new PropertyMetadata(DockedPanelMath.StandardHeight, Changed));

    public static readonly DependencyProperty PanelWidthProperty =
        DependencyProperty.Register(nameof(PanelWidth), typeof(double), typeof(DockedSessionLayout), new PropertyMetadata(DockedPanelMath.StandardWidth, Changed));

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((DockedSessionLayout)d).InvalidateMeasure();

    /// <summary>Where the user put the panel.</summary>
    public PanelDock Dock
    {
        get => (PanelDock)GetValue(DockProperty);
        set => SetValue(DockProperty, value);
    }

    /// <summary>Where it shows (set here): the right side falls back to the bottom while the view is narrow.</summary>
    public PanelDock ShownDock
    {
        get => (PanelDock)GetValue(ShownDockProperty);
        set => SetValue(ShownDockProperty, value);
    }

    public double PanelHeight
    {
        get => (double)GetValue(PanelHeightProperty);
        set => SetValue(PanelHeightProperty, value);
    }

    public double PanelWidth
    {
        get => (double)GetValue(PanelWidthProperty);
        set => SetValue(PanelWidthProperty, value);
    }

    private const double HandleThickness = 6;
    private const double Gap = 6;

    private UIElement? Transcript => Children.Count > 0 ? Children[0] : null;
    private UIElement? Input => Children.Count > 1 ? Children[1] : null;
    private UIElement? PanelPart => Children.Count > 2 ? Children[2] : null;
    private SplitHandle? Handle => Children.Count > 3 ? Children[3] as SplitHandle : null;

    private bool HasPanel => PanelPart is { Visibility: Visibility.Visible };

    private PanelDock? _shown;
    private double _panelShown;
    private double _sideWidth;
    private double _dragFrom;
    /// <summary>The size while the handle is dragged; saved to <see cref="PanelHeight"/> or <see cref="PanelWidth"/> when it is let go.</summary>
    private double? _live;
    private DockedFrames _frames;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height;
        if (Handle is { } handle) Attach(handle);
        _shown = HasPanel ? DockedPanelMath.Shown(Dock, width) : null;
        if (_shown is { } shown && ShownDock != shown) ShownDock = shown;
        double inputWidth = width, inputHeight, panelHeight = 0;
        switch (_shown)
        {
            case PanelDock.Trailing:
                _sideWidth = DockedPanelMath.Width(_live ?? PanelWidth, width);
                inputWidth = Math.Max(0, width - _sideWidth - HandleThickness);
                PanelPart!.Measure(new Size(_sideWidth, height));
                Handle?.Measure(new Size(HandleThickness, height));
                break;
            case PanelDock.Top or PanelDock.Bottom:
                var most = DockedPanelMath.Height(_live ?? PanelHeight, height);
                PanelPart!.Measure(new Size(width, most));
                panelHeight = Math.Min(PanelPart.DesiredSize.Height, most);
                Handle?.Measure(new Size(width, HandleThickness));
                break;
            default:
                PanelPart?.Measure(new Size(0, 0));
                Handle?.Measure(new Size(0, 0));
                break;
        }
        Input?.Measure(new Size(inputWidth, height));
        inputHeight = Input?.DesiredSize.Height ?? 0;
        _panelShown = _shown == PanelDock.Trailing ? _sideWidth : panelHeight;
        _frames = DockedPanelMath.Arrange(_shown, width, height, inputHeight, panelHeight, _sideWidth, HandleThickness, Gap);
        Transcript?.Measure(new Size(_frames.Transcript.Width, _frames.Transcript.Height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(Transcript, _frames.Transcript);
        Place(Input, _frames.Input);
        Place(PanelPart, _frames.Panel);
        Place(Handle, _frames.Handle);
        if (Handle is { } handle) handle.IsVertical = _shown == PanelDock.Trailing;
        return finalSize;
    }

    private static void Place(UIElement? element, ItemRect r) => element?.Arrange(new Rect(r.X, r.Y, r.Width, r.Height));

    private SplitHandle? _attached;

    private void Attach(SplitHandle handle)
    {
        if (ReferenceEquals(_attached, handle)) return;
        _attached = handle;
        handle.Started = () => _dragFrom = _panelShown;
        handle.Moved = OnHandleMoved;
        handle.Ended = OnHandleEnded;
    }

    /// <summary>The handle moved by <paramref name="delta"/> since the drag began (right or down is positive).</summary>
    private void OnHandleMoved(double delta)
    {
        _live = _shown switch
        {
            PanelDock.Trailing => DockedPanelMath.Width(_dragFrom - delta, ActualWidth),
            PanelDock.Top => DockedPanelMath.Height(_dragFrom + delta, ActualHeight),
            PanelDock.Bottom => DockedPanelMath.Height(_dragFrom - delta, ActualHeight),
            _ => null,
        };
        InvalidateMeasure();
    }

    private void OnHandleEnded()
    {
        if (_live is not { } size) return;
        _live = null;
        if (_shown == PanelDock.Trailing) PanelWidth = size;
        else PanelHeight = size;
        InvalidateMeasure();
    }

    /// <summary>The panel follows the grip while it is dragged.</summary>
    internal void DragPanel(double x, double y)
    {
        if (PanelPart is not { } panel) return;
        Canvas.SetZIndex(panel, 10);
        panel.RenderTransform = new TranslateTransform { X = x, Y = y };
    }

    /// <summary>The grip let go at <paramref name="point"/> (in this layout): the panel goes to the dock there. Null puts it back.</summary>
    internal void DropPanel(Point? point)
    {
        if (PanelPart is { } panel)
        {
            panel.RenderTransform = null;
            Canvas.SetZIndex(panel, 0);
        }
        if (point is not { } p) return;
        Dock = PanelDocks.Drop(p.X, p.Y, ActualWidth, ActualHeight);
        InvalidateMeasure();
    }
}

/// <summary>The line between the panel and the conversation: a thin line with a wider grab area and a resize cursor.</summary>
public sealed class SplitHandle : Grid
{
    private readonly Border _line = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Height = 1 };
    private bool _vertical;
    private Point? _from;

    public SplitHandle()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var brush) && brush is Brush b) _line.Background = b;
        Children.Add(_line);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        AutomationProperties.SetName(this, "Resize the panel");
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => End();
    }

    internal Action? Started { get; set; }
    internal Action<double>? Moved { get; set; }
    internal Action? Ended { get; set; }

    /// <summary>A line between left and right (it resizes widths); otherwise between top and bottom.</summary>
    public bool IsVertical
    {
        get => _vertical;
        set
        {
            if (_vertical == value) return;
            _vertical = value;
            _line.Width = value ? 1 : double.NaN;
            _line.Height = value ? double.NaN : 1;
            _line.HorizontalAlignment = value ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            _line.VerticalAlignment = value ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            ProtectedCursor = InputSystemCursor.Create(value ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
            AutomationProperties.SetName(this, value ? "Resize the side panel" : "Resize the panel");
        }
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!CapturePointer(e.Pointer)) return;
        _from = e.GetCurrentPoint(null).Position;
        Started?.Invoke();
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_from is not { } from) return;
        var p = e.GetCurrentPoint(null).Position;
        Moved?.Invoke(_vertical ? p.X - from.X : p.Y - from.Y);
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        End();
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void End()
    {
        if (_from is null) return;
        _from = null;
        Ended?.Invoke();
    }
}

/// <summary>The panel's grip: dragged, the panel follows it; let go, the panel docks where it was dropped.</summary>
public sealed class PanelGrip : Grid
{
    private Point? _from;
    private DockedSessionLayout? _layout;

    public PanelGrip()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => Cancel();
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _layout = FindLayout();
        if (_layout is null || !CapturePointer(e.Pointer)) return;
        _from = e.GetCurrentPoint(_layout).Position;
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_from is not { } from || _layout is null) return;
        var p = e.GetCurrentPoint(_layout).Position;
        _layout.DragPanel(p.X - from.X, p.Y - from.Y);
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_from is not null && _layout is { } layout)
        {
            _from = null;
            layout.DropPanel(e.GetCurrentPoint(layout).Position);
        }
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void Cancel()
    {
        if (_from is null) return;
        _from = null;
        _layout?.DropPanel(null);
    }

    private DockedSessionLayout? FindLayout()
    {
        for (DependencyObject? d = this; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is DockedSessionLayout l) return l;
        return null;
    }
}
