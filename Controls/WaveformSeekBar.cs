using CodaPulse.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace CodaPulse.Controls;

public sealed class WaveformSeekBar : Grid
{
    private const int BarCount = 48;
    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly double[] _heights = new double[BarCount];

    private double _progress;
    private bool _isDragging;
    private bool _isHover;
    private string _seed = string.Empty;

    private readonly SolidColorBrush _unplayedBrush = new(ThemeService.WaveformUnplayedColor);
    private readonly SolidColorBrush _hoverUnplayedBrush = new(ThemeService.WaveformHoverColor);

    public event Action<double>? SeekRequested;

    public double Progress
    {
        get => _progress;
        set
        {
            if (_isDragging) return;
            _progress = Math.Clamp(value, 0.0, 1.0);
            UpdateBarVisuals();
        }
    }

    public WaveformSeekBar()
    {
        Height = 36;
        Background = new SolidColorBrush(Colors.Transparent);
        VerticalAlignment = VerticalAlignment.Center;

        for (int i = 0; i < BarCount; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rect = new Rectangle
            {
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(1, 0, 1, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = _unplayedBrush,
                Height = 8
            };
            SetColumn(rect, i);
            Children.Add(rect);
            _bars[i] = rect;
        }

        SetTrackSeed("default");

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => _isDragging = false;
        PointerEntered += (_, _) =>
        {
            _isHover = true;
            UpdateBarVisuals(isHover: true);
        };
        PointerExited += (_, _) =>
        {
            _isHover = false;
            UpdateBarVisuals(isHover: false);
        };
        Loaded += (_, _) =>
        {
            ThemeService.ThemeChanged += OnThemeChanged;
            ApplyThemeColors();
        };
        Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(string _) => ApplyThemeColors();

    public void ApplyThemeColors()
    {
        _unplayedBrush.Color = ThemeService.WaveformUnplayedColor;
        _hoverUnplayedBrush.Color = ThemeService.WaveformHoverColor;
        UpdateBarVisuals(_isHover);
    }

    public void SetTrackSeed(string? trackId)
    {
        var key = string.IsNullOrWhiteSpace(trackId) ? "default" : trackId;
        if (string.Equals(_seed, key, StringComparison.Ordinal)) return;
        _seed = key;

        // Deterministic organic waveform silhouette per track
        unchecked
        {
            int hash = 23;
            foreach (var ch in key) hash = hash * 31 + ch;
            var rng = new Random(hash);

            for (int i = 0; i < BarCount; i++)
            {
                var pos = (double)i / (BarCount - 1);
                var envelope = 0.45 + 0.55 * Math.Sin(pos * Math.PI);
                var wave = 0.5 + 0.5 * Math.Sin(pos * 13.0 + (hash & 7));
                var jitter = rng.NextDouble();
                var norm = Math.Clamp(envelope * (0.45 * wave + 0.55 * jitter), 0.18, 1.0);
                _heights[i] = norm;
                _bars[i].Height = Math.Max(4.0, norm * 28.0);
            }
        }

        UpdateBarVisuals();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = true;
        CapturePointer(e.Pointer);
        UpdateFromPointer(e, commit: false);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        UpdateFromPointer(e, commit: false);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleasePointerCapture(e.Pointer);
        UpdateFromPointer(e, commit: true);
    }

    private void UpdateFromPointer(PointerRoutedEventArgs e, bool commit)
    {
        if (ActualWidth <= 0) return;
        var pt = e.GetCurrentPoint(this).Position;
        var ratio = Math.Clamp(pt.X / ActualWidth, 0.0, 1.0);
        _progress = ratio;
        UpdateBarVisuals(isHover: true);
        if (commit)
        {
            SeekRequested?.Invoke(ratio);
        }
    }

    private void UpdateBarVisuals(bool isHover = false)
    {
        var activeCount = (int)Math.Round(_progress * BarCount);
        for (int i = 0; i < BarCount; i++)
        {
            if (i < activeCount)
            {
                var t = (double)i / (BarCount - 1);
                _bars[i].Fill = new SolidColorBrush(SampleGradient(t));
            }
            else
            {
                _bars[i].Fill = isHover ? _hoverUnplayedBrush : _unplayedBrush;
            }
        }
    }

    private static Color SampleGradient(double t)
    {
        var c0 = ThemeService.GradientStartColor;
        var c1 = ThemeService.GradientMidColor;
        var c2 = ThemeService.GradientEndColor;
        t = Math.Clamp(t, 0.0, 1.0);
        if (t < 0.5)
        {
            var k = t * 2.0;
            return Color.FromArgb(
                255,
                (byte)(c0.R + (c1.R - c0.R) * k),
                (byte)(c0.G + (c1.G - c0.G) * k),
                (byte)(c0.B + (c1.B - c0.B) * k));
        }
        else
        {
            var k = (t - 0.5) * 2.0;
            return Color.FromArgb(
                255,
                (byte)(c1.R + (c2.R - c1.R) * k),
                (byte)(c1.G + (c2.G - c1.G) * k),
                (byte)(c1.B + (c2.B - c1.B) * k));
        }
    }
}
