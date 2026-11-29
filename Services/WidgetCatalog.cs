using System.Windows;
using System.Windows.Controls;

namespace TimeWidget.Services;

/// <summary>Single source of truth for the launchable widgets (tray menu + clock menu).</summary>
public static class WidgetCatalog
{
    public sealed record Entry(string Name, string Glyph, Func<Window> Create, bool SingleInstance = false, Type? WindowType = null);

    /// <summary>Groups separated in menus. Glyphs are Segoe Fluent Icons code points.</summary>
    public static readonly Entry[][] Groups =
    [
        [
            new("时钟", "\uE823", () => new MainWindow(), true, typeof(MainWindow)),
            new("闹钟与计时", "\uE916", () => new AlarmTimerWidgetWindow()),
            new("日历", "\uE787", () => new CalendarWidgetWindow()),
            new("课程表", "\uE7BE", () => new ScheduleWidgetWindow()),
        ],
        [
            new("媒体", "\uE8D6", () => new MediaWidgetWindow()),
            new("音频控制", "\uE767", () => new AudioControlWidgetWindow()),
            new("快捷设置", "\uE713", () => new SettingsWidgetWindow()),
            new("性能监视", "\uE9D9", () => new PerformanceWidgetWindow()),
            new("网络流量", "\uE8AB", () => new NetworkTrafficWidgetWindow(), true, typeof(NetworkTrafficWidgetWindow)),
            new("VPN 快捷方式", "\uE774", () => new VpnWidgetWindow()),
        ],
        [
            new("文件", "\uE8B7", () => new FolderWidgetWindow()),
            new("天气", "\uE753", () => new WeatherWidgetWindow()),
            new("AI 搜索", "\uE721", () => new AiSearchWidgetWindow()),
            new("记账", "\uE8C7", () => new FinanceWidgetWindow()),
        ],
    ];

    public static void Open(Entry entry)
    {
        Window? window = null;
        if (entry.SingleInstance && entry.WindowType is not null)
        {
            foreach (Window existing in Application.Current.Windows)
            {
                if (existing.GetType() == entry.WindowType)
                {
                    window = existing;
                    break;
                }
            }
        }

        window ??= entry.Create();
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>Appends launch items (with separators between groups) to a menu.</summary>
    public static void AddLaunchItems(ItemsControl menu, Func<Entry, bool>? filter = null)
    {
        bool first = true;
        foreach (Entry[] group in Groups)
        {
            var visible = group.Where(e => filter?.Invoke(e) ?? true).ToList();
            if (visible.Count == 0) continue;
            if (!first) menu.Items.Add(new Separator());
            first = false;
            foreach (Entry entry in visible)
            {
                MenuItem item = new() { Header = entry.Name, Icon = entry.Glyph };
                item.Click += (_, _) => Open(entry);
                menu.Items.Add(item);
            }
        }
    }
}
