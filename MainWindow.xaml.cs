using System.Runtime.InteropServices;
using CodaPulse.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace CodaPulse;

public sealed partial class MainWindow : Window
{
    private const int DefaultWidthDip = 920;
    private const int DefaultHeightDip = 560;
    private const int MinWidthDip = 780;
    private const int MinHeightDip = 480;

    private readonly AppSettingsService _settings = new();

    public event Action<bool>? WindowActiveChanged;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public MainWindow()
    {
        InitializeComponent();

        // Borderless custom titlebar with native Windows caption & snap controls
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ConfigureWindowChrome();
        ApplyTitleBarTheme();
        ThemeService.ThemeChanged += OnThemeChanged;

        Activated += (_, args) =>
        {
            var isActive = args.WindowActivationState != WindowActivationState.Deactivated;
            WindowActiveChanged?.Invoke(isActive);
        };

        AppWindow.Closing += (_, _) => PersistWindowBounds();
        Closed += (_, _) =>
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            PersistWindowBounds();
        };

        RootFrame.Navigate(typeof(MainPage), this);
    }

    private void OnThemeChanged(string _) => ApplyTitleBarTheme();

    private void ApplyTitleBarTheme()
    {
        TitleBarBrandText.FontFamily = ThemeService.HeadingFont;
        TitleBarSepText.FontFamily = ThemeService.MonoFont;
        TitleBarTrackText.FontFamily = ThemeService.MonoFont;

        try
        {
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = AppWindow.TitleBar;
                tb.PreferredHeightOption = TitleBarHeightOption.Standard;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = ThemeService.GetBrushColor("TextBodyBrush", Color.FromArgb(255, 0xA9, 0xB1, 0xD6));
                tb.ButtonInactiveForegroundColor = ThemeService.GetBrushColor("TextMutedBrush", Color.FromArgb(255, 0x56, 0x5F, 0x89));
                tb.ButtonHoverBackgroundColor = ThemeService.GetBrushColor("SurfaceCardBrush", Color.FromArgb(255, 0x29, 0x2E, 0x42));
                tb.ButtonHoverForegroundColor = ThemeService.GetBrushColor("TextPrimaryBrush", Color.FromArgb(255, 0xC0, 0xCA, 0xF5));
                tb.ButtonPressedBackgroundColor = ThemeService.GetBrushColor("BorderStrongBrush", Color.FromArgb(255, 0x41, 0x48, 0x68));
                tb.ButtonPressedForegroundColor = ThemeService.GetBrushColor("TextPrimaryBrush", Color.FromArgb(255, 0xC0, 0xCA, 0xF5));
            }
        }
        catch
        {
            // Graceful fallback if AppWindow customization is unavailable
        }
    }

    public void UpdateTitleBarSubtitle(string text)
    {
        TitleBarTrackText.Text = string.IsNullOrWhiteSpace(text) ? "Subsonic" : text;
    }

    private double GetScaleFactor()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96)
            {
                return dpi / 96.0;
            }
        }
        catch
        {
            // Fallback to 1.0
        }

        return 1.0;
    }

    private void ConfigureWindowChrome()
    {
        try
        {
            AppWindow.SetIcon("Assets/AppIcon.ico");

            var scale = GetScaleFactor();
            var minW = (int)Math.Round(MinWidthDip * scale);
            var minH = (int)Math.Round(MinHeightDip * scale);

            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = minW;
                presenter.PreferredMinimumHeight = minH;
            }

            RestoreOrApplyDefaultBounds(scale, minW, minH);
        }
        catch
        {
            // Graceful fallback if AppWindow customization is unavailable
        }
    }

    private void RestoreOrApplyDefaultBounds(double scale, int minW, int minH)
    {
        var savedW = _settings.WindowWidthDip;
        var savedH = _settings.WindowHeightDip;
        var savedX = _settings.WindowX;
        var savedY = _settings.WindowY;

        var widthDip = Math.Max(MinWidthDip, savedW ?? DefaultWidthDip);
        var heightDip = Math.Max(MinHeightDip, savedH ?? DefaultHeightDip);

        var targetW = Math.Max(minW, (int)Math.Round(widthDip * scale));
        var targetH = Math.Max(minH, (int)Math.Round(heightDip * scale));

        if (savedX.HasValue && savedY.HasValue)
        {
            var probeRect = new RectInt32(savedX.Value, savedY.Value, targetW, targetH);
            var display = DisplayArea.GetFromRect(probeRect, DisplayAreaFallback.Primary);
            var work = display.WorkArea;

            targetW = Math.Min(targetW, work.Width);
            targetH = Math.Min(targetH, work.Height);

            var clampedX = Math.Clamp(savedX.Value, work.X, Math.Max(work.X, work.X + work.Width - targetW));
            var clampedY = Math.Clamp(savedY.Value, work.Y, Math.Max(work.Y, work.Y + work.Height - targetH));

            AppWindow.MoveAndResize(new RectInt32(clampedX, clampedY, targetW, targetH));
            return;
        }

        // First launch: DPI-scaled 920x560 centered on primary work area
        var primary = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var primaryWork = primary.WorkArea;

        targetW = Math.Min(targetW, primaryWork.Width);
        targetH = Math.Min(targetH, primaryWork.Height);

        var centerX = primaryWork.X + Math.Max(0, (primaryWork.Width - targetW) / 2);
        var centerY = primaryWork.Y + Math.Max(0, (primaryWork.Height - targetH) / 2);

        AppWindow.MoveAndResize(new RectInt32(centerX, centerY, targetW, targetH));
    }

    private void PersistWindowBounds()
    {
        try
        {
            // Skip saving when minimized or maximized
            if (AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State != OverlappedPresenterState.Restored)
            {
                return;
            }

            var size = AppWindow.Size;
            var pos = AppWindow.Position;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            var scale = GetScaleFactor();
            var widthDip = (int)Math.Round(size.Width / scale);
            var heightDip = (int)Math.Round(size.Height / scale);

            if (widthDip < MinWidthDip || heightDip < MinHeightDip)
            {
                return;
            }

            _settings.WindowWidthDip = widthDip;
            _settings.WindowHeightDip = heightDip;
            _settings.WindowX = pos.X;
            _settings.WindowY = pos.Y;
        }
        catch
        {
            // Ignore persistence failures on shutdown
        }
    }
}
