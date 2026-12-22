using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace JetKVM.Desktop.Views;

/// <summary>
/// A Ken Burns slideshow of the built-in card art: each picture slowly zooms and pans, then
/// crossfades into the next, in shuffled order. Put it behind other content and set Opacity to fade it.
/// </summary>
public sealed class KenBurnsBackground : Grid
{
    private static readonly TimeSpan SlideLength = TimeSpan.FromSeconds(16);
    private static readonly TimeSpan FadeLength = TimeSpan.FromSeconds(3);

    /// <summary>Slow drift doesn't need 60 fps; this halves the work.</summary>
    private const int FrameRate = 30;

    private readonly Image[] _layers = [NewLayer(), NewLayer()];
    private readonly DispatcherTimer _timer = new();
    private readonly Random _random = new();
    private List<CardArt> _queue = [];
    private int _front;
    private bool _running;

    public KenBurnsBackground()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        foreach (var layer in _layers) Children.Add(layer);
        _timer.Interval = SlideLength - FadeLength;
        _timer.Tick += (_, _) => NextSlide();
    }

    public bool IsRunning => _running;

    public void Start()
    {
        if (_running) return;
        _running = true;
        Visibility = Visibility.Visible;
        NextSlide();
        _timer.Start();
    }

    public void Stop()
    {
        _running = false;
        _timer.Stop();
        foreach (var layer in _layers)
        {
            layer.BeginAnimation(OpacityProperty, null);
            layer.Opacity = 0;
            layer.Source = null;
            StopMotion(layer);
        }
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Keeps the current picture on screen but stops moving (e.g. while minimised).</summary>
    public void Pause()
    {
        if (!_running) return;
        _timer.Stop();
        foreach (var layer in _layers) StopMotion(layer);
    }

    public void Resume()
    {
        if (!_running) return;
        NextSlide();
        _timer.Start();
    }

    private void NextSlide()
    {
        var next = NextArt();
        if (next == null) return;
        var image = DeviceIcons.LoadImage(next.Reference, 1920);
        if (image == null) return;

        var incoming = _layers[1 - _front];
        var outgoing = _layers[_front];
        incoming.Source = image;
        Animate(incoming);

        var fade = new Duration(FadeLength);
        var fadeIn = new DoubleAnimation(0, 1, fade) { EasingFunction = new SineEase() };
        var fadeOut = new DoubleAnimation(outgoing.Opacity, 0, fade) { EasingFunction = new SineEase() };
        Timeline.SetDesiredFrameRate(fadeIn, FrameRate);
        Timeline.SetDesiredFrameRate(fadeOut, FrameRate);
        incoming.BeginAnimation(OpacityProperty, fadeIn);
        outgoing.BeginAnimation(OpacityProperty, fadeOut);
        _front = 1 - _front;
    }

    private CardArt? NextArt()
    {
        if (_queue.Count == 0)
        {
            _queue = CardArt.All.OrderBy(_ => _random.Next()).ToList();
            if (_queue.Count == 0) return null;
        }
        var art = _queue[^1];
        _queue.RemoveAt(_queue.Count - 1);
        return art;
    }

    /// <summary>A strong zoom (in or out) with a pan that never shows the picture's edges.</summary>
    private void Animate(Image layer)
    {
        var (scale, move) = Transforms(layer);
        var w = Math.Max(ActualWidth, 1);
        var h = Math.Max(ActualHeight, 1);

        var zoomIn = _random.Next(2) == 0;
        var near = 1.15 + _random.NextDouble() * 0.05;   // least zoom
        var far = 1.45 + _random.NextDouble() * 0.15;    // most zoom
        var (s0, s1) = zoomIn ? (near, far) : (far, near);

        // The picture overflows by (scale - 1) / 2 on each side; stay inside the smaller overflow.
        var room = (Math.Min(s0, s1) - 1) / 2 * 0.9;
        double Pick() => (_random.NextDouble() * 2 - 1) * room;
        var (x0, y0, x1, y1) = (Pick() * w, Pick() * h, Pick() * w, Pick() * h);

        if (!SystemParameters.ClientAreaAnimation)
        {
            // Windows animations are off: hold still, just crossfade.
            scale.ScaleX = scale.ScaleY = near;
            move.X = move.Y = 0;
            return;
        }

        var length = new Duration(SlideLength + FadeLength);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        DoubleAnimation Anim(double from, double to)
        {
            var a = new DoubleAnimation(from, to, length) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(a, FrameRate);
            return a;
        }
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(s0, s1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(s0, s1));
        move.BeginAnimation(TranslateTransform.XProperty, Anim(x0, x1));
        move.BeginAnimation(TranslateTransform.YProperty, Anim(y0, y1));
    }

    private static void StopMotion(Image layer)
    {
        var (scale, move) = Transforms(layer);
        // Freeze where it is rather than jumping back.
        var (sx, x, y) = (scale.ScaleX, move.X, move.Y);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.BeginAnimation(TranslateTransform.YProperty, null);
        scale.ScaleX = scale.ScaleY = sx;
        move.X = x;
        move.Y = y;
    }

    private static (ScaleTransform, TranslateTransform) Transforms(Image layer)
    {
        var group = (TransformGroup)layer.RenderTransform;
        return ((ScaleTransform)group.Children[0], (TranslateTransform)group.Children[1]);
    }

    private static Image NewLayer() => new()
    {
        // Rendered once to a GPU texture; the zoom and pan then only move the texture instead of
        // re-scaling the picture every frame.
        CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = false },
        Stretch = Stretch.UniformToFill,
        Opacity = 0,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = new TransformGroup { Children = { new ScaleTransform(1.2, 1.2), new TranslateTransform() } },
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
