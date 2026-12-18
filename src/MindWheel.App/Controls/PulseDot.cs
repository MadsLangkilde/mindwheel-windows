using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MindWheel.App.Controls;

/// <summary>
/// A small green dot that gently pulses while something runs (a factory card whose session works). It takes its own
/// fixed room in the layout, so the pulse never moves what is around it; the pulse runs only while it is shown.
/// </summary>
public sealed class PulseDot : Grid
{
    private const double Size = 8;
    private readonly Ellipse _dot;
    private bool _pulsing;

    public PulseDot()
    {
        Width = Size;
        Height = Size;
        _dot = new Ellipse
        {
            Width = Size,
            Height = Size,
            Fill = Application.Current.Resources.TryGetValue("SystemFillColorSuccessBrush", out var brush) && brush is Brush b
                ? b : new SolidColorBrush(Microsoft.UI.Colors.SeaGreen),
        };
        Children.Add(_dot);
        Loaded += (_, _) => Update();
        Unloaded += (_, _) => Stop();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Update());
    }

    private void Update()
    {
        if (Visibility == Visibility.Visible && IsLoaded) Start();
        else Stop();
    }

    private void Start()
    {
        if (_pulsing) return;
        _pulsing = true;
        var visual = ElementCompositionPreview.GetElementVisual(_dot);
        var compositor = visual.Compositor;
        visual.CenterPoint = new Vector3((float)(Size / 2), (float)(Size / 2), 0);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 1f);
        fade.InsertKeyFrame(0.5f, 0.35f);
        fade.InsertKeyFrame(1f, 1f);
        fade.Duration = TimeSpan.FromSeconds(1.6);
        fade.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", fade);

        var grow = compositor.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0f, Vector3.One);
        grow.InsertKeyFrame(0.5f, new Vector3(0.8f, 0.8f, 1f));
        grow.InsertKeyFrame(1f, Vector3.One);
        grow.Duration = TimeSpan.FromSeconds(1.6);
        grow.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Scale", grow);
    }

    private void Stop()
    {
        if (!_pulsing) return;
        _pulsing = false;
        var visual = ElementCompositionPreview.GetElementVisual(_dot);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        visual.Opacity = 1f;
        visual.Scale = Vector3.One;
    }
}
