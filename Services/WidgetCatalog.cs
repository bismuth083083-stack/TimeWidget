using System.Windows;
using System.Windows.Controls;

namespace TimeWidget.Services;

/// <summary>Single source of truth for the launchable widgets (tray menu + clock menu).</summary>
public static class WidgetCatalog
{
    public sealed record Entry(string Name, string Glyph, Func<Window> Create, Type WindowType)
    {
        public string Key => WindowType.Name;
    }

    /// <summary>Groups separated in menus. Glyphs are Segoe Fluent Icons code points.</summary>
    public static readonly Entry[][] Groups =
    [
        [
            new("时钟", "\uE823", () => new MainWindow(), typeof(MainWindow)),
            new("闹钟与计时", "\uE916", () => new AlarmTimerWidgetWindow(), typeof(AlarmTimerWidgetWindow)),
            new("日历", "\uE787", () => new CalendarWidgetWindow(), typeof(CalendarWidgetWindow)),
            new("课程表", "\uE7BE", () => new ScheduleWidgetWindow(), typeof(ScheduleWidgetWindow)),
        ],
        [
            new("媒体", "\uE8D6", () => new MediaWidgetWindow(), typeof(MediaWidgetWindow)),
            new("音频控制", "\uE767", () => new AudioControlWidgetWindow(), typeof(AudioControlWidgetWindow)),
            new("快捷设置", "\uE713", () => new SettingsWidgetWindow(), typeof(SettingsWidgetWindow)),
            new("性能监视", "\uE9D9", () => new PerformanceWidgetWindow(), typeof(PerformanceWidgetWindow)),
            new("网络流量", "\uE8AB", () => new NetworkTrafficWidgetWindow(), typeof(NetworkTrafficWidgetWindow)),
            new("VPN 快捷方式", "\uE774", () => new VpnWidgetWindow(), typeof(VpnWidgetWindow)),
        ],
        [
            new("文件", "\uE8B7", () => new FolderWidgetWindow(), typeof(FolderWidgetWindow)),
            new("天气", "\uE753", () => new WeatherWidgetWindow(), typeof(WeatherWidgetWindow)),
            new("AI 搜索", "\uE721", () => new AiSearchWidgetWindow(), typeof(AiSearchWidgetWindow)),
            new("记账", "\uE8C7", () => new FinanceWidgetWindow(), typeof(FinanceWidgetWindow)),
        ],
    ];

    public static IEnumerable<Entry> AllEntries => Groups.SelectMany(g => g);

    public static Entry? FindByType(Type windowType)
        => AllEntries.FirstOrDefault(e => e.WindowType == windowType);

    public static Entry? FindByKey(string key)
        => AllEntries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal));

    public static Window? FindOpenWindow(Entry entry)
    {
        if (Application.Current is null) return null;
        foreach (Window existing in Application.Current.Windows)
        {
            if (existing.GetType() == entry.WindowType)
            {
                return existing;
            }
        }
        return null;
    }

    public static bool IsOpen(Entry entry) => FindOpenWindow(entry)?.IsVisible == true;

    public static void Open(Entry entry, bool activate = true)
    {
        Window? window = FindOpenWindow(entry);
        window ??= entry.Create();
        if (!window.IsVisible)
        {
            if (!activate) window.ShowActivated = false;
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (activate) window.Activate();
        WidgetLayoutService.NotifyLayoutChanged();
    }

    public static void Close(Entry entry)
    {
        if (Application.Current is null) return;
        List<Window> matches = [];
        foreach (Window existing in Application.Current.Windows)
        {
            if (existing.GetType() == entry.WindowType)
            {
                matches.Add(existing);
            }
        }

        foreach (Window window in matches)
        {
            window.Close();
        }
    }

    public static bool Toggle(Entry entry)
    {
        if (IsOpen(entry))
        {
            Close(entry);
            return false;
        }

        Open(entry, activate: false);
        return true;
    }

    /// <summary>
    /// Appends multi-select checkable widget toggle items (with separators between groups) to a menu.
    /// Items stay open on click so users can toggle multiple widgets in one pass.
    /// </summary>
    public static void AddLaunchItems(ItemsControl menu, Func<Entry, bool>? filter = null)
    {
        List<(MenuItem Item, Entry Entry)> tracked = [];
        bool first = true;
        foreach (Entry[] group in Groups)
        {
            var visible = group.Where(e => filter?.Invoke(e) ?? true).ToList();
            if (visible.Count == 0) continue;
            if (!first) menu.Items.Add(new Separator());
            first = false;
            foreach (Entry entry in visible)
            {
                MenuItem item = new()
                {
                    Header = entry.Name,
                    Icon = entry.Glyph,
                    IsCheckable = true,
                    StaysOpenOnClick = true
                };
                item.Click += (_, _) =>
                {
                    if (item.IsChecked)
                    {
                        Open(entry, activate: false);
                    }
                    else
                    {
                        Close(entry);
                    }
                    item.IsChecked = IsOpen(entry);
                };
                menu.Items.Add(item);
                tracked.Add((item, entry));
            }
        }

        void SyncChecks()
        {
            foreach (var (item, entry) in tracked)
            {
                item.IsChecked = IsOpen(entry);
            }
        }

        if (menu is ContextMenu contextMenu)
        {
            contextMenu.Opened += (_, _) => SyncChecks();
        }
        else if (menu is MenuItem parentItem)
        {
            parentItem.SubmenuOpened += (_, _) => SyncChecks();
        }

        SyncChecks();
    }
}
