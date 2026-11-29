using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TimeWidget.Models;
using TimeWidget.Services;

namespace TimeWidget;

public partial class CalendarWidgetWindow : Window
{
    private const int MinYear = 2000;
    private const int MaxYear = 2099;

    private readonly List<CalendarEventInfo> _events = [];
    private readonly List<CalendarEventInfo> _googleEvents = [];
    private WidgetSettings _settings = new();
    private DateTime _displayMonth;
    private DateTime _selectedDate;
    private bool _isLoaded;
    private bool _isSyncingGoogle;

    public CalendarWidgetWindow()
    {
        InitializeComponent();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.Load();
        Topmost = _settings.CalendarTopmost;
        TopmostMenuItem.IsChecked = _settings.CalendarTopmost;
        LockMenuItem.IsChecked = _settings.CalendarIsLocked;
        ResizeMenuItem.IsChecked = _settings.CalendarIsResizable;
        ApplyResizeMode();
        if (_settings.CalendarWidth.HasValue && _settings.CalendarHeight.HasValue)
        {
            Width = _settings.CalendarWidth.Value;
            Height = _settings.CalendarHeight.Value;
        }

        RestorePosition();

        _events.Clear();
        _events.AddRange(CalendarEventStore.Load());
        _googleEvents.Clear();
        _googleEvents.AddRange(GoogleCalendarService.LoadCachedEvents());

        DateTime today = DateTime.Today;
        _selectedDate = IsInRange(today) ? today : new DateTime(2026, 1, 1);
        _displayMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
        RefreshCalendar();
        UpdateGoogleSyncStatusFromSettings();
        _isLoaded = true;

        if (GoogleCalendarService.LoadSettings().IsConfigured)
        {
            _ = SyncGoogleCalendarAsync(silent: true);
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveSettings();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.CalendarIsLocked)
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
        _settings.CalendarTopmost = TopmostMenuItem.IsChecked;
        Topmost = _settings.CalendarTopmost;
        SaveSettings();
    }

    private void LockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.CalendarIsLocked = LockMenuItem.IsChecked;
        SaveSettings();
    }

    private void ResizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.CalendarIsResizable = ResizeMenuItem.IsChecked;
        ApplyResizeMode();
        SaveSettings();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isLoaded || !_settings.CalendarIsResizable)
        {
            return;
        }

        WindowSnapService.SnapResize(this);
        SaveSettings();
    }

    private void TodayMenuItem_Click(object sender, RoutedEventArgs e) => GoToday();
    private void TodayButton_Click(object sender, RoutedEventArgs e) => GoToday();

    private void AddEventMenuItem_Click(object sender, RoutedEventArgs e)
    {
        AddEvent(_selectedDate);
    }

    private async void SyncGoogleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!GoogleCalendarService.LoadSettings().IsConfigured)
        {
            if (!OpenGoogleConfigDialog()) return;
        }

        await SyncGoogleCalendarAsync(silent: false);
    }

    private async void ConfigureGoogleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (OpenGoogleConfigDialog())
        {
            await SyncGoogleCalendarAsync(silent: false);
        }
    }

    private bool OpenGoogleConfigDialog()
    {
        GoogleCalendarConfigDialog dialog = new() { Owner = this };
        return dialog.ShowDialog() == true;
    }

    private async Task SyncGoogleCalendarAsync(bool silent)
    {
        if (_isSyncingGoogle) return;
        _isSyncingGoogle = true;
        SyncGoogleMenuItem.IsEnabled = false;
        SyncGoogleButton.IsEnabled = false;
        SetGoogleStatus("Google 同步中…", isError: false);

        try
        {
            DateTime start = _displayMonth.AddMonths(-2);
            DateTime end = _displayMonth.AddMonths(4);
            GoogleSyncResult result = await GoogleCalendarService.SyncAsync(start, end);
            _googleEvents.Clear();
            _googleEvents.AddRange(result.Events);
            RefreshCalendar();

            if (result.Success)
            {
                SetGoogleStatus($"Google {DateTime.Now:HH:mm} ({result.Events.Count})", isError: false);
            }
            else
            {
                SetGoogleStatus("Google 同步失败", isError: true);
                if (!silent)
                {
                    ThemedMessageBox.Show(this, result.Message, "谷歌日历同步", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
        finally
        {
            _isSyncingGoogle = false;
            SyncGoogleMenuItem.IsEnabled = true;
            SyncGoogleButton.IsEnabled = true;
        }
    }

    private void UpdateGoogleSyncStatusFromSettings()
    {
        GoogleCalendarSettings gs = GoogleCalendarService.LoadSettings();
        if (gs.IsConfigured && gs.LastSyncedAtUtc.HasValue)
        {
            DateTime local = gs.LastSyncedAtUtc.Value.ToLocalTime().DateTime;
            SetGoogleStatus($"Google {local:HH:mm}", isError: false);
        }
    }

    private void SetGoogleStatus(string text, bool isError)
    {
        GoogleSyncStatusText.Text = text;
        GoogleSyncStatusText.Foreground = Res<Brush>(isError ? "WarningBrush" : "InfoBrush");
        GoogleSyncStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void PreviousMonthButton_Click(object sender, RoutedEventArgs e)
    {
        ChangeMonth(-1);
    }

    private void NextMonthButton_Click(object sender, RoutedEventArgs e)
    {
        ChangeMonth(1);
    }

    private void EventsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EventsListBox.SelectedItem is CalendarEventInfo eventInfo)
        {
            EditEvent(eventInfo);
        }
    }

    private void EditEventButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: CalendarEventInfo eventInfo })
        {
            EditEvent(eventInfo);
        }
    }

    private async void DeleteEventButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: CalendarEventInfo eventInfo } || eventInfo.IsReadOnly)
        {
            return;
        }

        string prompt = eventInfo.IsGoogle ? "确定要从谷歌日历删除这条日程吗？" : "确定要删除这条日程吗？";
        MessageBoxResult result = ThemedMessageBox.Show(this, prompt, "日历", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        if (eventInfo.IsGoogle)
        {
            var (ok, msg) = await GoogleCalendarService.DeleteGoogleEventAsync(eventInfo);
            if (!ok)
            {
                ThemedMessageBox.Show(this, msg, "谷歌日历", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _googleEvents.Remove(eventInfo);
            GoogleCalendarService.SaveCachedEvents(_googleEvents);
            RefreshCalendar();
            return;
        }

        _events.Remove(eventInfo);
        SaveEventsAndRefresh();
    }

    private void ChangeMonth(int delta)
    {
        DateTime target = _displayMonth.AddMonths(delta);
        if (target.Year < MinYear || target.Year > MaxYear)
        {
            return;
        }

        int selectedDay = Math.Min(_selectedDate.Day, DateTime.DaysInMonth(target.Year, target.Month));
        _displayMonth = target;
        _selectedDate = new DateTime(target.Year, target.Month, selectedDay);
        RefreshCalendar();
    }

    private void GoToday()
    {
        DateTime today = DateTime.Today;
        if (!IsInRange(today))
        {
            today = new DateTime(2026, 1, 1);
        }

        _selectedDate = today;
        _displayMonth = new DateTime(today.Year, today.Month, 1);
        RefreshCalendar();
    }

    private void RefreshCalendar()
    {
        string month = _displayMonth.ToString("MMMM", CultureInfo.InvariantCulture);
        MonthTitleText.Text = $"{month} {_displayMonth.Year.ToString(CultureInfo.InvariantCulture)}";
        MonthTitleText.HighlightStart = 0;
        MonthTitleText.HighlightLength = Math.Min(3, month.Length);
        CalendarDaysGrid.Children.Clear();

        int firstOffset = ((int)_displayMonth.DayOfWeek + 6) % 7;
        DateTime firstCellDate = _displayMonth.AddDays(-firstOffset);

        for (int i = 0; i < 42; i++)
        {
            CalendarDaysGrid.Children.Add(CreateDayCell(firstCellDate.AddDays(i)));
        }

        RefreshEventsList();
    }

    private Border CreateDayCell(DateTime date)
    {
        bool isCurrentMonth = date.Month == _displayMonth.Month && date.Year == _displayMonth.Year;
        bool isSelected = date.Date == _selectedDate.Date;
        bool isToday = date.Date == DateTime.Today;
        bool hasLocalEvents = isCurrentMonth && _events.Any(item => item.Date.Date == date.Date);
        bool hasGoogleEvents = isCurrentMonth && _googleEvents.Any(item => item.Date.Date == date.Date);
        bool hasEvents = hasLocalEvents || hasGoogleEvents;
        bool isWeekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

        Brush selectedBg = isToday ? Res<Brush>("AccentSoftBrush") : Res<Brush>("ChipHoverBrush");

        Border border = new()
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(12),
            BorderBrush = isSelected && !isToday ? Res<Brush>("AccentStrokeBrush") : Brushes.Transparent,
            BorderThickness = isSelected && !isToday ? new Thickness(1) : new Thickness(0),
            Background = isSelected ? selectedBg : Brushes.Transparent,
            Cursor = Cursors.Hand,
            Tag = date
        };

        StackPanel panel = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        TextBlock dayText = new()
        {
            Text = date.Day.ToString(CultureInfo.InvariantCulture),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Res<FontFamily>("DisplayFont"),
            FontSize = 13,
            FontWeight = isToday || isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isToday
                ? Res<Brush>("OnAccentText")
                : isCurrentMonth
                    ? isWeekend ? Res<Brush>("TextMutedBrush") : Res<Brush>("TextPrimaryBrush")
                    : Res<Brush>("TextMutedBrush"),
            Opacity = isCurrentMonth || isToday ? 1.0 : 0.45
        };

        Border dayBadge = new()
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = isToday ? Res<Brush>("AccentBrush") : Brushes.Transparent,
            Child = dayText
        };
        panel.Children.Add(dayBadge);

        panel.Children.Add(new Border
        {
            Width = 4,
            Height = 4,
            Margin = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = hasLocalEvents
                ? Res<Brush>("AccentBrush")
                : hasGoogleEvents ? Res<Brush>("InfoBrush") : Brushes.Transparent
        });

        border.Child = panel;
        border.MouseLeftButtonDown += DayCell_MouseLeftButtonDown;
        border.MouseEnter += (_, _) =>
        {
            if (!isSelected)
            {
                border.Background = Res<Brush>("ChipBrush");
            }
        };
        border.MouseLeave += (_, _) =>
        {
            border.Background = isSelected ? selectedBg : Brushes.Transparent;
        };

        return border;
    }

    private void DayCell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: DateTime date })
        {
            return;
        }

        _selectedDate = date.Date;
        if (date.Year != _displayMonth.Year || date.Month != _displayMonth.Month)
        {
            _displayMonth = new DateTime(date.Year, date.Month, 1);
        }

        RefreshCalendar();
        if (e.ClickCount >= 2)
        {
            AddEvent(date);
        }
    }

    private void RefreshEventsList()
    {
        SelectedDateText.Text = _selectedDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        List<CalendarEventInfo> dayEvents = _events
            .Concat(_googleEvents)
            .Where(item => item.Date.Date == _selectedDate.Date)
            .OrderBy(item => item.TimeText)
            .ToList();

        EventsListBox.ItemsSource = dayEvents;
        NoEventsText.Visibility = dayEvents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EventsListBox.Visibility = dayEvents.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddEvent(DateTime date)
    {
        CalendarEventEditDialog dialog = new(date.Date)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            _events.Add(dialog.EventInfo);
            SaveEventsAndRefresh();
        }
    }

    private async void EditEvent(CalendarEventInfo eventInfo)
    {
        if (eventInfo.IsReadOnly)
        {
            return;
        }

        CalendarEventEditDialog dialog = new(eventInfo.Date.Date, eventInfo)
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (eventInfo.IsGoogle)
        {
            CalendarEventInfo updated = dialog.EventInfo;
            updated.Source = eventInfo.Source;
            updated.ExternalId = eventInfo.ExternalId;
            updated.IsReadOnly = false;
            var (ok, msg) = await GoogleCalendarService.UpdateGoogleEventAsync(updated);
            if (!ok)
            {
                ThemedMessageBox.Show(this, msg, "谷歌日历", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int gIndex = _googleEvents.FindIndex(item => item.ExternalId == eventInfo.ExternalId);
            if (gIndex >= 0) _googleEvents[gIndex] = updated;
            GoogleCalendarService.SaveCachedEvents(_googleEvents);
            RefreshCalendar();
            return;
        }

        int index = _events.FindIndex(item => item.Id == eventInfo.Id);
        if (index >= 0)
        {
            _events[index] = dialog.EventInfo;
            SaveEventsAndRefresh();
        }
    }

    private void SaveEventsAndRefresh()
    {
        CalendarEventStore.Save(_events);
        RefreshCalendar();
    }

    private void RestorePosition()
    {
        if (_settings.CalendarLeft.HasValue && _settings.CalendarTop.HasValue)
        {
            Left = _settings.CalendarLeft.Value;
            Top = _settings.CalendarTop.Value;
            WindowSnapService.KeepWindowOnScreen(this);
        }
    }

    private void SaveSettings()
    {
        SettingsStore.Update(settings =>
        {
            settings.CalendarLeft = Left;
            settings.CalendarTop = Top;
            settings.CalendarWidth = Width;
            settings.CalendarHeight = Height;
            settings.CalendarTopmost = Topmost;
            settings.CalendarIsLocked = LockMenuItem.IsChecked;
            settings.CalendarIsResizable = ResizeMenuItem.IsChecked;
        });
    }

    private void ApplyResizeMode()
    {
        MinWidth = 360;
        MinHeight = 480;
        ResizeMode = _settings.CalendarIsResizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
    }

    private static bool IsInRange(DateTime date)
    {
        return date.Year is >= MinYear and <= MaxYear;
    }

    private static T Res<T>(string key)
    {
        return (T)Application.Current.FindResource(key);
    }
}
