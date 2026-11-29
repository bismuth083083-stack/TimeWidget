using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using TimeWidget.Services;
using Forms = System.Windows.Forms;

namespace TimeWidget;

public partial class App : Application
{
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _applicationIcon;
    private Stream? _applicationIconStream;
    private ContextMenu? _trayMenu;
    private Window? _trayAnchor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WidgetAppearanceService.Initialize();
        WidgetLayoutService.Initialize(this);
        if (!string.Equals(
                Environment.GetEnvironmentVariable("TIMEWIDGET_SKIP_STARTUP_REGISTRATION"),
                "1",
                StringComparison.Ordinal))
        {
            StartupService.EnableCurrentUserStartup();
        }

        InitializeTrayIcon();
        WidgetLayoutService.RestoreLayoutOnStartup();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        WidgetLayoutService.BeginShutdown();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _applicationIcon?.Dispose();
        _applicationIcon = null;
        _applicationIconStream?.Dispose();
        _applicationIconStream = null;

        base.OnExit(e);
    }

    private void InitializeTrayIcon()
    {
        // The tray menu is a themed WPF ContextMenu rather than the stock WinForms ContextMenuStrip.
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = LoadApplicationIcon(),
            Text = "TimeWidget",
            Visible = true
        };
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Right) Dispatcher.InvokeAsync(ShowTrayMenu);
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.InvokeAsync(() => WidgetCatalog.Open(WidgetCatalog.Groups[0][0]));
    }

    private ContextMenu BuildTrayMenu()
    {
        ContextMenu menu = new() { Placement = PlacementMode.MousePoint };
        WidgetCatalog.AddLaunchItems(menu);
        menu.Items.Add(new Separator());
        MenuItem accent = new() { Header = "强调色设置…", Icon = "\uE790" };
        accent.Click += (_, _) => new AccentColorDialog(WidgetAppearanceService.CurrentAccentColor).ShowDialog();
        menu.Items.Add(accent);
        MenuItem exit = new() { Header = "退出 TimeWidget", Icon = "\uE7E8" };
        exit.Click += (_, _) =>
        {
            WidgetLayoutService.BeginShutdown();
            Shutdown();
        };
        menu.Items.Add(exit);
        menu.Closed += (_, _) => _trayAnchor?.Hide();
        return menu;
    }

    private void ShowTrayMenu()
    {
        // A WPF popup only dismisses correctly when the app owns the foreground window,
        // so activate an invisible 1×1 anchor before opening the menu.
        _trayAnchor ??= new Window
        {
            Width = 1,
            Height = 1,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true,
            Title = "TimeWidget tray"
        };
        _trayMenu ??= BuildTrayMenu();

        _trayAnchor.Show();
        _trayAnchor.Activate();
        SetForegroundWindow(new WindowInteropHelper(_trayAnchor).Handle);
        _trayMenu.PlacementTarget = _trayAnchor;
        _trayMenu.IsOpen = true;
    }

    private Icon LoadApplicationIcon()
    {
        try
        {
            var resource = GetResourceStream(
                new Uri("pack://application:,,,/Assets/AppIcon.ico", UriKind.Absolute));
            if (resource is not null)
            {
                _applicationIconStream = resource.Stream;
                _applicationIcon = new Icon(_applicationIconStream);
                return _applicationIcon;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to load the application icon: {ex}");
        }

        return SystemIcons.Application;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
