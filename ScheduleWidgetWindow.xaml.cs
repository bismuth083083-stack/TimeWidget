using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TimeWidget.Models;
using TimeWidget.Services;

namespace TimeWidget;

public partial class ScheduleWidgetWindow : Window
{
    private const int MaxSections = 12;
    private readonly TimeSpan[] _sectionStarts =
    [
        new(8, 0, 0), new(8, 55, 0), new(10, 0, 0), new(10, 55, 0),
        new(14, 0, 0), new(14, 55, 0), new(16, 0, 0), new(16, 55, 0),
        new(19, 0, 0), new(19, 55, 0), new(20, 50, 0), new(21, 45, 0)
    ];

    private readonly List<CourseScheduleInfo> _courses = [];
    private WidgetSettings _settings = new();
    private DateTime _termStartDate;
    private int _displayWeek;
    private bool _isLoaded;

    public ScheduleWidgetWindow()
    {
        InitializeComponent();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.Load();
        Topmost = _settings.ScheduleTopmost;
        TopmostMenuItem.IsChecked = _settings.ScheduleTopmost;
        LockMenuItem.IsChecked = _settings.ScheduleIsLocked;
        ResizeMenuItem.IsChecked = _settings.ScheduleIsResizable;
        ThemeMenuItem.IsChecked = _settings.ScheduleIsLightMode;
        ApplyResizeMode();
        ApplyTheme();

        if (_settings.ScheduleWidth.HasValue && _settings.ScheduleHeight.HasValue)
        {
            Width = _settings.ScheduleWidth.Value;
            Height = Math.Min(_settings.ScheduleHeight.Value, 512);
        }

        RestorePosition();
        _termStartDate = GetTermStartDate();
        _displayWeek = GetCurrentWeek();
        _courses.Clear();
        _courses.AddRange(CourseScheduleStore.Load());
        RefreshSchedule();
        _isLoaded = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ScheduleIsLocked)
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
        _settings.ScheduleTopmost = TopmostMenuItem.IsChecked;
        Topmost = _settings.ScheduleTopmost;
        SaveSettings();
    }

    private void LockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.ScheduleIsLocked = LockMenuItem.IsChecked;
        SaveSettings();
    }

    private void ResizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.ScheduleIsResizable = ResizeMenuItem.IsChecked;
        ApplyResizeMode();
        SaveSettings();
    }

    private void ThemeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.ScheduleIsLightMode = ThemeMenuItem.IsChecked;
        ApplyTheme();
        SaveSettings();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isLoaded || !_settings.ScheduleIsResizable)
        {
            return;
        }

        WindowSnapService.SnapResize(this);
        SaveSettings();
    }

    private void PreviousWeekButton_Click(object sender, RoutedEventArgs e)
    {
        _displayWeek = Math.Max(1, _displayWeek - 1);
        RefreshSchedule();
    }

    private void NextWeekButton_Click(object sender, RoutedEventArgs e)
    {
        _displayWeek = Math.Min(30, _displayWeek + 1);
        RefreshSchedule();
    }

    private void CurrentWeekButton_Click(object sender, RoutedEventArgs e) => GoCurrentWeek();
    private void CurrentWeekMenuItem_Click(object sender, RoutedEventArgs e) => GoCurrentWeek();
    private void AddCourseButton_Click(object sender, RoutedEventArgs e) => AddCourse();
    private void AddCourseMenuItem_Click(object sender, RoutedEventArgs e) => AddCourse();

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void GoCurrentWeek()
    {
        _displayWeek = GetCurrentWeek();
        RefreshSchedule();
    }

    private void AddCourse()
    {
        CourseEditDialog dialog = new()
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            _courses.Add(dialog.Course);
            SaveCoursesAndRefresh();
        }
    }

    private void EditCourse(CourseScheduleInfo course)
    {
        CourseEditDialog dialog = new(course)
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        int index = _courses.FindIndex(item => item.Id == course.Id);
        if (index >= 0)
        {
            _courses[index] = dialog.Course;
            SaveCoursesAndRefresh();
        }
    }

    private void DeleteCourse(CourseScheduleInfo course)
    {
        MessageBoxResult result = ThemedMessageBox.Show(this, $"确定要删除课程「{course.CourseName}」吗？", "课程表", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _courses.RemoveAll(item => item.Id == course.Id);
        SaveCoursesAndRefresh();
    }

    private void SaveCoursesAndRefresh()
    {
        CourseScheduleStore.Save(_courses);
        RefreshSchedule();
    }

    private void RefreshSchedule()
    {
        DateTime today = DateTime.Today;
        WeekTitleText.Text = $"第 {_displayWeek} 周";
        DateText.Text = today.ToString("yyyy/MM/dd dddd", CultureInfo.InvariantCulture);
        BuildScheduleGrid();
        RefreshBottomInfo();
    }

    private void BuildScheduleGrid()
    {
        ScheduleGrid.Children.Clear();
        ScheduleGrid.RowDefinitions.Clear();
        ScheduleGrid.ColumnDefinitions.Clear();
        ScheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

        for (int day = 1; day <= 7; day++)
        {
            ScheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 40 });
        }

        ScheduleGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
        for (int section = 1; section <= MaxSections; section++)
        {
            ScheduleGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        }

        int todayDay = ToCourseDay(DateTime.Today.DayOfWeek);
        AddGridRules();
        AddCornerCell();
        for (int day = 1; day <= 7; day++)
        {
            AddDayHeader(day, day == todayDay);
        }

        for (int section = 1; section <= MaxSections; section++)
        {
            AddSectionHeader(section);
        }

        foreach (CourseScheduleInfo course in _courses.Where(IsCourseVisibleInWeek))
        {
            AddCourseCard(course);
        }
    }

    private void AddGridRules()
    {
        Brush rule = ResourceBrush("RuleBrush");

        // Horizontal 1px Swiss grid lines below the header and between sections.
        for (int row = 0; row < MaxSections; row++)
        {
            Border hLine = new()
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = rule,
                IsHitTestVisible = false
            };
            Grid.SetRow(hLine, row);
            Grid.SetColumn(hLine, 0);
            Grid.SetColumnSpan(hLine, 8);
            ScheduleGrid.Children.Add(hLine);
        }

        // Vertical 1px Swiss grid lines separating section numbers and each weekday column.
        for (int col = 0; col < 7; col++)
        {
            Border vLine = new()
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = rule,
                IsHitTestVisible = false
            };
            Grid.SetColumn(vLine, col);
            Grid.SetRow(vLine, 0);
            Grid.SetRowSpan(vLine, MaxSections + 1);
            ScheduleGrid.Children.Add(vLine);
        }
    }

    private void AddCornerCell()
    {
        TextBlock text = new()
        {
            Text = "#",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Res<FontFamily>("DisplayFont"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = ResourceBrush("TextMutedBrush")
        };
        ScheduleGrid.Children.Add(text);
    }

    private void AddDayHeader(int day, bool isToday)
    {
        bool isWeekend = day >= 6;
        Border border = new()
        {
            Margin = new Thickness(2, 1, 2, 2),
            CornerRadius = new CornerRadius(8),
            Background = isToday ? ResourceBrush("AccentSoftBrush") : Brushes.Transparent
        };
        TextBlock text = new()
        {
            Text = DayName(day),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Res<FontFamily>("UiFont"),
            FontSize = 11,
            FontWeight = isToday ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = isToday
                ? ResourceBrush("AccentBrush")
                : isWeekend ? ResourceBrush("TextMutedBrush") : ResourceBrush("TextSecondaryBrush")
        };
        border.Child = text;
        Grid.SetColumn(border, day);
        ScheduleGrid.Children.Add(border);
    }

    private void AddSectionHeader(int section)
    {
        TextBlock text = new()
        {
            Text = section.ToString(CultureInfo.InvariantCulture),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Res<FontFamily>("DisplayFont"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = ResourceBrush("TextMutedBrush")
        };
        Grid.SetRow(text, section);
        ScheduleGrid.Children.Add(text);
    }

    private void AddCourseCard(CourseScheduleInfo course)
    {
        bool isCurrent = IsCurrentCourse(course);
        Brush accentStrip = isCurrent ? ResourceBrush("AccentBrush") : ColorBrush(course.Color, 0.92);
        Border card = new()
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(9),
            Background = ColorBrush(course.Color, isCurrent ? 0.34 : 0.22),
            BorderBrush = isCurrent ? ResourceBrush("AccentBrush") : ColorBrush(course.Color, 0.45),
            BorderThickness = new Thickness(isCurrent ? 1.5 : 1),
            Padding = new Thickness(6, 4, 5, 4),
            Tag = course,
            Cursor = Cursors.Hand,
            ToolTip = $"{course.CourseName}\n{course.Location}\n{course.Teacher}\n第 {course.StartWeek}-{course.EndWeek} 周 · {FormatWeekType(course.WeekType)}"
        };

        Grid content = new();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border bar = new()
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 1, 0, 1),
            Background = accentStrip
        };
        content.Children.Add(bar);

        StackPanel panel = new() { Margin = new Thickness(5, 0, 0, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = course.CourseName,
            FontFamily = Res<FontFamily>("UiFont"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = ResourceBrush("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(course.Location) ? "未填教室" : course.Location,
            Margin = new Thickness(0, 2, 0, 0),
            FontFamily = Res<FontFamily>("UiFont"),
            FontSize = 9.5,
            FontWeight = FontWeights.Normal,
            Foreground = ResourceBrush("TextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"{course.StartSection}-{course.EndSection} · {course.Teacher}",
            Margin = new Thickness(0, 1, 0, 0),
            FontFamily = Res<FontFamily>("UiFont"),
            FontSize = 8.5,
            FontWeight = FontWeights.Normal,
            Foreground = ResourceBrush("TextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(panel, 1);
        content.Children.Add(panel);

        card.Child = content;
        card.MouseLeftButtonDown += CourseCard_MouseLeftButtonDown;
        ContextMenu menu = new();
        MenuItem editItem = new() { Header = "编辑课程", Icon = "\uE70F" };
        editItem.Click += (_, _) => EditCourse(course);
        MenuItem deleteItem = new() { Header = "删除课程", Icon = "\uE74D" };
        deleteItem.Click += (_, _) => DeleteCourse(course);
        menu.Items.Add(editItem);
        menu.Items.Add(deleteItem);
        card.ContextMenu = menu;

        Grid.SetColumn(card, course.DayOfWeek);
        Grid.SetRow(card, Math.Clamp(course.StartSection, 1, MaxSections));
        Grid.SetRowSpan(card, Math.Clamp(course.EndSection - course.StartSection + 1, 1, MaxSections));
        ScheduleGrid.Children.Add(card);
    }

    private void CourseCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 && sender is Border { Tag: CourseScheduleInfo course })
        {
            EditCourse(course);
            e.Handled = true;
        }
    }

    private void RefreshBottomInfo()
    {
        int todayDay = ToCourseDay(DateTime.Today.DayOfWeek);
        List<CourseScheduleInfo> todayCourses = _courses
            .Where(item => item.DayOfWeek == todayDay && IsCourseVisibleInWeek(item))
            .OrderBy(item => item.StartSection)
            .ToList();

        TodayCoursesText.Text = todayCourses.Count == 0
            ? "No courses today"
            : string.Join("  ·  ", todayCourses.Select(item => $"{item.StartSection}-{item.EndSection} {item.CourseName}"));

        CourseScheduleInfo? nextCourse = todayCourses
            .Where(item => GetSectionStart(item.StartSection) > DateTime.Now.TimeOfDay)
            .OrderBy(item => item.StartSection)
            .FirstOrDefault();

        CourseScheduleInfo? currentCourse = todayCourses.FirstOrDefault(IsCurrentCourse);
        if (currentCourse is not null)
        {
            NextCourseText.Text = $"Now: {currentCourse.CourseName} · {currentCourse.Location}";
        }
        else if (nextCourse is not null)
        {
            NextCourseText.Text = $"Next: {GetSectionStart(nextCourse.StartSection):hh\\:mm} {nextCourse.CourseName} · {nextCourse.Location}";
        }
        else
        {
            NextCourseText.Text = "Next: no more courses today";
        }
    }

    private bool IsCourseVisibleInWeek(CourseScheduleInfo course)
    {
        if (_displayWeek < course.StartWeek || _displayWeek > course.EndWeek)
        {
            return false;
        }

        return course.WeekType switch
        {
            CourseWeekType.Odd => _displayWeek % 2 == 1,
            CourseWeekType.Even => _displayWeek % 2 == 0,
            _ => true
        };
    }

    private bool IsCurrentCourse(CourseScheduleInfo course)
    {
        if (course.DayOfWeek != ToCourseDay(DateTime.Today.DayOfWeek) || !IsCourseVisibleInWeek(course))
        {
            return false;
        }

        TimeSpan now = DateTime.Now.TimeOfDay;
        TimeSpan start = GetSectionStart(course.StartSection);
        TimeSpan end = GetSectionStart(course.EndSection).Add(TimeSpan.FromMinutes(45));
        return now >= start && now <= end;
    }

    private DateTime GetTermStartDate()
    {
        if (_settings.ScheduleTermStartDate.HasValue)
        {
            return StartOfWeek(_settings.ScheduleTermStartDate.Value.Date);
        }

        return StartOfWeek(DateTime.Today);
    }

    private int GetCurrentWeek()
    {
        int week = (int)Math.Floor((DateTime.Today.Date - _termStartDate).TotalDays / 7) + 1;
        return Math.Clamp(week, 1, 30);
    }

    private static DateTime StartOfWeek(DateTime date)
    {
        int offset = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-offset).Date;
    }

    private void RestorePosition()
    {
        if (_settings.ScheduleLeft.HasValue && _settings.ScheduleTop.HasValue)
        {
            Left = _settings.ScheduleLeft.Value;
            Top = _settings.ScheduleTop.Value;
            WindowSnapService.KeepWindowOnScreen(this);
        }
    }

    private void SaveSettings()
    {
        SettingsStore.Update(settings =>
        {
            settings.ScheduleLeft = Left;
            settings.ScheduleTop = Top;
            settings.ScheduleWidth = Width;
            settings.ScheduleHeight = Height;
            settings.ScheduleTopmost = Topmost;
            settings.ScheduleIsLocked = LockMenuItem.IsChecked;
            settings.ScheduleIsResizable = ResizeMenuItem.IsChecked;
            settings.ScheduleIsLightMode = ThemeMenuItem.IsChecked;
            settings.ScheduleTermStartDate = _termStartDate;
        });
    }

    private void ApplyResizeMode()
    {
        MinWidth = 372;
        MinHeight = 432;
        ResizeMode = _settings.ScheduleIsResizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
    }

    private void ApplyTheme()
    {
        string[] themeKeys =
        [
            "MainBackground", "ChipBrush", "ChipHoverBrush", "RuleBrush", "StrokeBrush",
            "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush", "AccentText", "AccentSoftBrush"
        ];

        if (_settings.ScheduleIsLightMode)
        {
            Resources["MainBackground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F6F8FC"));
            Resources["ChipBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#12000000"));
            Resources["ChipHoverBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E000000"));
            Resources["RuleBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#22000000"));
            Resources["StrokeBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E000000"));
            Resources["TextPrimaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF141821"));
            Resources["TextSecondaryBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B8141821"));
            Resources["TextMutedBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#78141821"));
            Resources["AccentText"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFD9382C"));
            Resources["AccentSoftBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#24FF4A3D"));
        }
        else
        {
            foreach (string key in themeKeys)
            {
                Resources.Remove(key);
            }
        }

        if (_isLoaded)
        {
            RefreshSchedule();
        }
    }

    private Brush ResourceBrush(string key)
    {
        return TryFindResource(key) as Brush ?? Res<Brush>(key);
    }

    private static T Res<T>(string key)
    {
        return (T)Application.Current.FindResource(key);
    }

    private static Brush ColorBrush(string color, double opacity = 1)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(color));
        brush.Opacity = opacity;
        return brush;
    }

    private TimeSpan GetSectionStart(int section)
    {
        int index = Math.Clamp(section, 1, _sectionStarts.Length) - 1;
        return _sectionStarts[index];
    }

    private static int ToCourseDay(DayOfWeek day)
    {
        return day == DayOfWeek.Sunday ? 7 : (int)day;
    }

    private static string DayName(int day)
    {
        return day switch
        {
            1 => "Mon",
            2 => "Tue",
            3 => "Wed",
            4 => "Thu",
            5 => "Fri",
            6 => "Sat",
            _ => "Sun"
        };
    }

    private static string FormatWeekType(CourseWeekType weekType)
    {
        return weekType switch
        {
            CourseWeekType.Odd => "Odd",
            CourseWeekType.Even => "Even",
            _ => "All"
        };
    }
}
