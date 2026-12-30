using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI;

namespace CodaPulse;

public sealed partial class MainWindow : Window
{
    public event Action<bool>? WindowActiveChanged;

    public MainWindow()
    {
        InitializeComponent();

        // Borderless custom titlebar with native Windows caption & snap controls
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ConfigureWindowChrome();

        Activated += (_, args) =>
        {
            var isActive = args.WindowActivationState != WindowActivationState.Deactivated;
            WindowActiveChanged?.Invoke(isActive);
        };

        RootFrame.Navigate(typeof(MainPage), this);
    }

    public void UpdateTitleBarSubtitle(string text)
    {
        TitleBarTrackText.Text = string.IsNullOrWhiteSpace(text) ? "Subsonic" : text;
    }

    private void ConfigureWindowChrome()
    {
        try
        {
            AppWindow.SetIcon("Assets/AppIcon.ico");

            // Compact landscape layout (~920x560 default)
            AppWindow.Resize(new SizeInt32(920, 560));

            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 780;
                presenter.PreferredMinimumHeight = 480;
            }

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = AppWindow.TitleBar;
                tb.PreferredHeightOption = TitleBarHeightOption.Standard;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = Color.FromArgb(255, 0xA9, 0xB1, 0xD6);
                tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 0x56, 0x5F, 0x89);
                tb.ButtonHoverBackgroundColor = Color.FromArgb(255, 0x29, 0x2E, 0x42);
                tb.ButtonHoverForegroundColor = Color.FromArgb(255, 0xC0, 0xCA, 0xF5);
                tb.ButtonPressedBackgroundColor = Color.FromArgb(255, 0x41, 0x48, 0x68);
                tb.ButtonPressedForegroundColor = Color.FromArgb(255, 0xC0, 0xCA, 0xF5);
            }
        }
        catch
        {
            // Graceful fallback if AppWindow customization is unavailable
        }
    }
}
