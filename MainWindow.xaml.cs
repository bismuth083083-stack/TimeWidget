using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TimeWidget.Models;
using TimeWidget.Services;

namespace TimeWidget;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private WidgetSettings _settings = new();
    private bool _isLoaded;

    public MainWindow()
    {
        InitializeComponent();
        WidgetCatalog.AddLaunchItems(OpenWidgetsMenuItem, e => e.WindowType != typeof(MainWindow));

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => UpdateClock();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.Load();

        Topmost = _settings.Topmost;
        TopmostMenuItem.IsChecked = _settings.Topmost;
        LockMenuItem.IsChecked = _settings.IsLocked;
        ResizeMenuItem.IsChecked = _settings.IsResizable;
        ApplyResizeMode();

        if (_settings.Width.HasValue && _settings.Height.HasValue)
        {
            Width = _settings.Width.Value;
            Height = _settings.Height.Value;
        }

        if (_settings.Left.HasValue && _settings.Top.HasValue)
        {
            Left = _settings.Left.Value;
            Top = _settings.Top.Value;
            KeepWindowOnScreen();
        }

        UpdateClock();
        _timer.Start();
        _isLoaded = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.IsLocked)
        {
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            WindowSnapService.SnapToScreen(this);
            SaveSettings();
        }
    }

    private void TopmostMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.Topmost = TopmostMenuItem.IsChecked;
        Topmost = _settings.Topmost;
        SaveSettings();
    }

    private void LockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsLocked = LockMenuItem.IsChecked;
        SaveSettings();
    }

    private void ResizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsResizable = ResizeMenuItem.IsChecked;
        ApplyResizeMode();
        SaveSettings();
    }

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void UpdateClock()
    {
        DateTime now = DateTime.Now;
        string timeText = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        string weekday = now.ToString("dddd", CultureInfo.InvariantCulture);
        string datePrefix = $"{now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)} ";
        TimeText.Text = timeText;
        TimeText.HighlightStart = 0;
        TimeText.HighlightLength = 1;
        DateText.Text = $"{datePrefix}{weekday}";
        DateText.HighlightStart = datePrefix.Length;
        DateText.HighlightLength = Math.Min(4, weekday.Length);
        WeekInfoText.Text = $"W{ISOWeek.GetWeekOfYear(now):00} · D{now.DayOfYear:000}";
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isLoaded || !_settings.IsResizable)
        {
            return;
        }

        WindowSnapService.SnapResize(this);
        SaveSettings();
    }

    private void ApplyResizeMode()
    {
        MinWidth = 292;
        MinHeight = 152;
        ResizeMode = _settings.IsResizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
    }

    private void SaveSettings()
    {
        SettingsStore.Update(settings =>
        {
            settings.Left = Left;
            settings.Top = Top;
            settings.Width = Width;
            settings.Height = Height;
            settings.Topmost = Topmost;
            settings.IsLocked = LockMenuItem.IsChecked;
            settings.IsResizable = ResizeMenuItem.IsChecked;
        });
    }

    private void KeepWindowOnScreen()
    {
        WindowSnapService.KeepWindowOnScreen(this);
    }
}
