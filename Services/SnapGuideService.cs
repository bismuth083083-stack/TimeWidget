using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TimeWidget.Services;

public static class SnapGuideService
{
    private static readonly DispatcherTimer HideTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(650)
    };

    private static Window? _verticalGuide;
    private static Window? _horizontalGuide;

    static SnapGuideService()
    {
        HideTimer.Tick += (_, _) =>
        {
            HideTimer.Stop();
            HideAll();
        };
    }

    public static void ShowVertical(double x, bool autoHide = true)
    {
        Window guide = GetOrCreateGuide(ref _verticalGuide);
        UpdateBrush(guide);
        guide.Left = Math.Round(x);
        guide.Top = SystemParameters.VirtualScreenTop;
        guide.Width = 1.5;
        guide.Height = SystemParameters.VirtualScreenHeight;
        ShowGuide(guide, autoHide);
    }

    public static void ShowHorizontal(double y, bool autoHide = true)
    {
        Window guide = GetOrCreateGuide(ref _horizontalGuide);
        UpdateBrush(guide);
        guide.Left = SystemParameters.VirtualScreenLeft;
        guide.Top = Math.Round(y);
        guide.Width = SystemParameters.VirtualScreenWidth;
        guide.Height = 1.5;
        ShowGuide(guide, autoHide);
    }

    public static void HideVertical() => _verticalGuide?.Hide();
    public static void HideHorizontal() => _horizontalGuide?.Hide();

    public static void HideAll()
    {
        HideTimer.Stop();
        _verticalGuide?.Hide();
        _horizontalGuide?.Hide();
    }

    private static void UpdateBrush(Window guide)
    {
        Brush guideBrush = Application.Current?.TryFindResource("AccentBrush") as Brush
            ?? new SolidColorBrush(Color.FromRgb(0xFF, 0x4A, 0x3D));
        guide.Background = guideBrush;
    }

    private static Window GetOrCreateGuide(ref Window? guide)
    {
        if (guide is not null)
        {
            return guide;
        }

        guide = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            AllowsTransparency = true,
            Opacity = 0.85,
            Topmost = true,
            IsHitTestVisible = false,
            ShowActivated = false,
            Focusable = false
        };
        UpdateBrush(guide);
        return guide;
    }

    private static void ShowGuide(Window guide, bool autoHide)
    {
        if (!guide.IsVisible)
        {
            guide.Show();
        }

        HideTimer.Stop();
        if (autoHide)
        {
            HideTimer.Start();
        }
    }
}
