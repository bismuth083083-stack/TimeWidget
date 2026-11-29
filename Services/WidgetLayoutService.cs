using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using TimeWidget.Models;

namespace TimeWidget.Services;

/// <summary>
/// Persists the open widget set and live window coordinates continuously, on graceful shutdown,
/// and on unhandled exceptions (including background-thread crashes), then restores them on startup.
/// </summary>
public static class WidgetLayoutService
{
    private static readonly object SnapshotLock = new();
    private static readonly HashSet<Window> TrackedWindows = [];
    private static readonly Dictionary<string, (double Left, double Top)> LastKnownPositions = new(StringComparer.Ordinal);
    private static List<string> _lastKnownOpenKeys = [];

    private static DispatcherTimer? _debounceTimer;
    private static bool _initialized;
    private static bool _isRestoring;
    private static volatile bool _isShuttingDown;

    public static void Initialize(Application app)
    {
        if (_initialized) return;
        _initialized = true;

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            SaveLayoutSnapshot();
        };

        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));

        app.DispatcherUnhandledException += (_, _) => SaveLayoutSnapshotOnCrash(isUiThread: true);
        app.SessionEnding += (_, _) => BeginShutdown();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => SaveLayoutSnapshotOnCrash(isUiThread: false);
    }

    public static void RestoreLayoutOnStartup()
    {
        _isRestoring = true;
        try
        {
            WidgetSettings settings = SettingsStore.Load();
            List<WidgetCatalog.Entry> toOpen = [];

            if (settings.HasSavedLayout && settings.OpenWidgets is { Count: > 0 })
            {
                HashSet<string> seen = new(StringComparer.Ordinal);
                foreach (string key in settings.OpenWidgets)
                {
                    if (!seen.Add(key)) continue;
                    WidgetCatalog.Entry? entry = WidgetCatalog.FindByKey(key);
                    if (entry is not null) toOpen.Add(entry);
                }
            }

            if (toOpen.Count == 0)
            {
                // First launch (or empty saved layout): always show the Clock widget.
                toOpen.Add(WidgetCatalog.Groups[0][0]);
            }

            foreach (WidgetCatalog.Entry entry in toOpen)
            {
                try
                {
                    WidgetCatalog.Open(entry, activate: false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to restore widget {entry.Key}: {ex.Message}");
                }
            }
        }
        finally
        {
            _isRestoring = false;
        }

        ScheduleSave();
    }

    /// <summary>
    /// Locks out individual Window.Closed removals and flushes the full current layout to disk
    /// before application shutdown closes windows one by one.
    /// </summary>
    public static void BeginShutdown()
    {
        if (_isShuttingDown) return;
        SaveLayoutSnapshot();
        _isShuttingDown = true;
    }

    public static void NotifyLayoutChanged()
    {
        if (_isShuttingDown || _isRestoring) return;
        ScheduleSave();
    }

    public static void SaveLayoutSnapshot()
    {
        if (_isShuttingDown || _isRestoring) return;

        try
        {
            List<string> openKeys = [];
            Dictionary<string, (double Left, double Top)> positions = new(StringComparer.Ordinal);

            if (Application.Current is not null)
            {
                foreach (Window window in Application.Current.Windows)
                {
                    if (!window.IsVisible) continue;
                    WidgetCatalog.Entry? entry = WidgetCatalog.FindByType(window.GetType());
                    if (entry is null) continue;

                    if (!openKeys.Contains(entry.Key))
                    {
                        openKeys.Add(entry.Key);
                    }

                    if (double.IsFinite(window.Left) && double.IsFinite(window.Top))
                    {
                        positions[entry.Key] = (window.Left, window.Top);
                    }
                }
            }

            lock (SnapshotLock)
            {
                _lastKnownOpenKeys = openKeys;
                foreach (var kv in positions)
                {
                    LastKnownPositions[kv.Key] = kv.Value;
                }
            }

            PersistToSettings(openKeys, positions);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SaveLayoutSnapshot failed: {ex.Message}");
        }
    }

    private static void SaveLayoutSnapshotOnCrash(bool isUiThread)
    {
        try
        {
            if (isUiThread)
            {
                SaveLayoutSnapshot();
                _isShuttingDown = true;
                return;
            }

            _isShuttingDown = true;
            List<string> openKeys;
            Dictionary<string, (double Left, double Top)> positions;
            lock (SnapshotLock)
            {
                openKeys = [.. _lastKnownOpenKeys];
                positions = new Dictionary<string, (double Left, double Top)>(LastKnownPositions, StringComparer.Ordinal);
            }

            if (openKeys.Count > 0 || positions.Count > 0)
            {
                PersistToSettings(openKeys, positions);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Crash layout snapshot failed: {ex.Message}");
        }
    }

    private static void PersistToSettings(
        List<string> openKeys,
        Dictionary<string, (double Left, double Top)> positions)
    {
        SettingsStore.Update(settings =>
        {
            settings.HasSavedLayout = true;
            settings.OpenWidgets = openKeys;

            foreach (var (key, (left, top)) in positions)
            {
                ApplyPositionToSettings(settings, key, left, top);
            }
        });
    }

    private static void ApplyPositionToSettings(WidgetSettings s, string key, double left, double top)
    {
        switch (key)
        {
            case nameof(MainWindow):
                s.Left = left; s.Top = top;
                break;
            case nameof(FolderWidgetWindow):
                s.FolderLeft = left; s.FolderTop = top;
                break;
            case nameof(MediaWidgetWindow):
                s.MediaLeft = left; s.MediaTop = top;
                break;
            case nameof(WeatherWidgetWindow):
                s.WeatherLeft = left; s.WeatherTop = top;
                break;
            case nameof(AlarmTimerWidgetWindow):
                s.TimerLeft = left; s.TimerTop = top;
                break;
            case nameof(AiSearchWidgetWindow):
                s.AiSearch ??= new();
                s.AiSearch.Left = left; s.AiSearch.Top = top;
                break;
            case nameof(CalendarWidgetWindow):
                s.CalendarLeft = left; s.CalendarTop = top;
                break;
            case nameof(ScheduleWidgetWindow):
                s.ScheduleLeft = left; s.ScheduleTop = top;
                break;
            case nameof(VpnWidgetWindow):
                s.VpnLeft = left; s.VpnTop = top;
                break;
            case nameof(SettingsWidgetWindow):
                s.QuickSettingsLeft = left; s.QuickSettingsTop = top;
                break;
            case nameof(PerformanceWidgetWindow):
                s.PerformanceLeft = left; s.PerformanceTop = top;
                break;
            case nameof(NetworkTrafficWidgetWindow):
                s.NetworkTrafficLeft = left; s.NetworkTrafficTop = top;
                break;
            case nameof(AudioControlWidgetWindow):
                s.AudioControlLeft = left; s.AudioControlTop = top;
                break;
            case nameof(FinanceWidgetWindow):
                s.FinanceLeft = left; s.FinanceTop = top;
                break;
        }
    }

    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !ReferenceEquals(e.OriginalSource, window)) return;
        if (WidgetCatalog.FindByType(window.GetType()) is null) return;
        if (!TrackedWindows.Add(window)) return;

        window.LocationChanged += OnWindowGeometryChanged;
        window.SizeChanged += OnWindowGeometryChanged;
        window.Closed += OnTrackedWindowClosed;

        if (!_isRestoring && !_isShuttingDown)
        {
            ScheduleSave();
        }
    }

    private static void OnWindowGeometryChanged(object? sender, EventArgs e)
    {
        if (_isShuttingDown || _isRestoring) return;

        if (sender is Window window
            && WidgetCatalog.FindByType(window.GetType()) is { } entry
            && double.IsFinite(window.Left)
            && double.IsFinite(window.Top))
        {
            lock (SnapshotLock)
            {
                LastKnownPositions[entry.Key] = (window.Left, window.Top);
            }
        }

        ScheduleSave();
    }

    private static void OnTrackedWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.LocationChanged -= OnWindowGeometryChanged;
            window.SizeChanged -= OnWindowGeometryChanged;
            window.Closed -= OnTrackedWindowClosed;
            TrackedWindows.Remove(window);
        }

        if (!_isShuttingDown && !_isRestoring)
        {
            // Persist immediately when the user explicitly closes a single widget.
            SaveLayoutSnapshot();
        }
    }

    private static void ScheduleSave()
    {
        if (_debounceTimer is null || _isShuttingDown || _isRestoring) return;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }
}
