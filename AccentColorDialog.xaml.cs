using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TimeWidget.Services;

namespace TimeWidget;

public partial class AccentColorDialog : Window
{
    private static readonly (string Name, string Hex)[] Presets =
    [
        ("构成主义红", "#FF4A3D"),
        ("国际橙", "#FF6B2C"),
        ("琥珀金", "#F59E0B"),
        ("翡翠绿", "#10B981"),
        ("冰川青", "#06B6D4"),
        ("钴蓝", "#3B82F6"),
        ("电光紫", "#8B5CF6"),
        ("洋红", "#EC4899"),
        ("瑞士白", "#F5F7FA"),
    ];

    private readonly Color _originalColor;
    private readonly bool _originalAccentFromWallpaper;
    private int _wallpaperPreviewVersion;
    private double _hue;
    private double _sat = 1;
    private double _val = 1;
    private bool _updating;
    private bool _draggingSv;
    private bool _draggingHue;

    public Color SelectedColor { get; private set; }

    public AccentColorDialog(Color initialColor)
    {
        InitializeComponent();
        _originalColor = initialColor;
        _originalAccentFromWallpaper = WidgetAppearanceService.CurrentAccentFromWallpaper;
        SelectedColor = initialColor;
        BuildPresets();
        Loaded += (_, _) =>
        {
            WidgetAppearanceService.SetAccentFromWallpaper(false);
            _updating = true;
            try
            {
                WallpaperAutoCheckBox.IsChecked = _originalAccentFromWallpaper;
            }
            finally { _updating = false; }

            SetFromColor(initialColor, updateLive: false);
        };
    }

    private void BuildPresets()
    {
        PresetGrid.Children.Clear();
        foreach (var (name, hex) in Presets)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            Button swatch = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(3),
                Padding = new Thickness(0),
                ToolTip = $"{name} ({hex})",
                Background = new SolidColorBrush(c),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Style = (Style)Application.Current.FindResource("IconButtonStyle")
            };
            swatch.Click += (_, _) => SetFromColor(c, updateLive: true);
            PresetGrid.Children.Add(swatch);
        }
    }

    private void SetFromColor(Color c, bool updateLive)
    {
        _updating = true;
        try
        {
            SelectedColor = Color.FromRgb(c.R, c.G, c.B);
            RgbToHsv(SelectedColor, out _hue, out _sat, out _val);
            UpdatePaletteVisuals();
            string hex = $"#{SelectedColor.R:X2}{SelectedColor.G:X2}{SelectedColor.B:X2}";
            HexTextBox.Text = hex;
            RTextBox.Text = SelectedColor.R.ToString(CultureInfo.InvariantCulture);
            GTextBox.Text = SelectedColor.G.ToString(CultureInfo.InvariantCulture);
            BTextBox.Text = SelectedColor.B.ToString(CultureInfo.InvariantCulture);
            PreviewHexText.Text = hex;
            if (updateLive)
            {
                _wallpaperPreviewVersion++;
                WidgetAppearanceService.ApplyAccentColor(SelectedColor);
            }
        }
        finally { _updating = false; }
    }

    private void UpdateFromHsv()
    {
        _updating = true;
        try
        {
            SelectedColor = HsvToRgb(_hue, _sat, _val);
            UpdatePaletteVisuals();
            string hex = $"#{SelectedColor.R:X2}{SelectedColor.G:X2}{SelectedColor.B:X2}";
            HexTextBox.Text = hex;
            RTextBox.Text = SelectedColor.R.ToString(CultureInfo.InvariantCulture);
            GTextBox.Text = SelectedColor.G.ToString(CultureInfo.InvariantCulture);
            BTextBox.Text = SelectedColor.B.ToString(CultureInfo.InvariantCulture);
            PreviewHexText.Text = hex;
            _wallpaperPreviewVersion++;
            WidgetAppearanceService.ApplyAccentColor(SelectedColor);
        }
        finally { _updating = false; }
    }

    private void UpdatePaletteVisuals()
    {
        SvHueBase.Fill = new SolidColorBrush(HsvToRgb(_hue, 1, 1));
        if (SvSurface.ActualWidth > 0 && SvSurface.ActualHeight > 0)
        {
            Canvas.SetLeft(SvReticle, Math.Clamp(_sat * SvSurface.ActualWidth - 7, -7, SvSurface.ActualWidth - 7));
            Canvas.SetTop(SvReticle, Math.Clamp((1 - _val) * SvSurface.ActualHeight - 7, -7, SvSurface.ActualHeight - 7));
        }

        if (HueBar.ActualWidth > 0)
        {
            Canvas.SetLeft(HueThumb, Math.Clamp(_hue / 360.0 * HueBar.ActualWidth - 4, 0, HueBar.ActualWidth - 8));
        }
    }

    private void SvSurface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = true;
        SvSurface.CaptureMouse();
        PickSv(e.GetPosition(SvSurface));
        e.Handled = true;
    }

    private void SvSurface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingSv) PickSv(e.GetPosition(SvSurface));
    }

    private void SvSurface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSv) return;
        _draggingSv = false;
        SvSurface.ReleaseMouseCapture();
    }

    private void PickSv(Point p)
    {
        if (SvSurface.ActualWidth <= 0 || SvSurface.ActualHeight <= 0) return;
        _sat = Math.Clamp(p.X / SvSurface.ActualWidth, 0, 1);
        _val = Math.Clamp(1 - p.Y / SvSurface.ActualHeight, 0, 1);
        UpdateFromHsv();
    }

    private void HueBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingHue = true;
        HueBar.CaptureMouse();
        PickHue(e.GetPosition(HueBar));
        e.Handled = true;
    }

    private void HueBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingHue) PickHue(e.GetPosition(HueBar));
    }

    private void HueBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingHue) return;
        _draggingHue = false;
        HueBar.ReleaseMouseCapture();
    }

    private void PickHue(Point p)
    {
        if (HueBar.ActualWidth <= 0) return;
        _hue = Math.Clamp(p.X / HueBar.ActualWidth, 0, 0.9999) * 360.0;
        UpdateFromHsv();
    }

    private void HexTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        string raw = HexTextBox.Text.Trim();
        if (!raw.StartsWith('#')) raw = "#" + raw;
        if (raw.Length != 7) return;
        try
        {
            Color c = (Color)ColorConverter.ConvertFromString(raw);
            SetFromColor(c, updateLive: true);
        }
        catch { }
    }

    private void RgbTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (byte.TryParse(RTextBox.Text.Trim(), out byte r)
            && byte.TryParse(GTextBox.Text.Trim(), out byte g)
            && byte.TryParse(BTextBox.Text.Trim(), out byte b))
        {
            SetFromColor(Color.FromRgb(r, g, b), updateLive: true);
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e) =>
        SetFromColor(Color.FromRgb(0xFF, 0x4A, 0x3D), updateLive: true);

    private async void WallpaperAutoCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (WallpaperAutoCheckBox.IsChecked == true)
        {
            await ExtractWallpaperAccentLiveAsync();
        }
        else
        {
            _wallpaperPreviewVersion++;
        }
    }

    private async void RefreshWallpaperAccentButton_Click(object sender, RoutedEventArgs e)
    {
        await ExtractWallpaperAccentLiveAsync();
    }

    private async Task ExtractWallpaperAccentLiveAsync()
    {
        int previewVersion = ++_wallpaperPreviewVersion;
        RefreshWallpaperAccentButton.IsEnabled = false;
        try
        {
            Cam16ColorScheme? scheme = await WidgetAppearanceService.ExtractWallpaperSchemeAsync();
            if (previewVersion == _wallpaperPreviewVersion && scheme is not null)
            {
                SetFromColor(scheme.PrimaryAccent, updateLive: false);
                WidgetAppearanceService.ApplyAccentColor(scheme.PrimaryAccent);
            }
        }
        finally
        {
            RefreshWallpaperAccentButton.IsEnabled = true;
        }
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        WidgetAppearanceService.SaveAccentPreferences(SelectedColor, WallpaperAutoCheckBox.IsChecked == true);
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    protected override void OnClosed(EventArgs e)
    {
        _wallpaperPreviewVersion++;
        if (DialogResult != true)
        {
            WidgetAppearanceService.ApplyAccentColor(_originalColor);
            WidgetAppearanceService.SetAccentFromWallpaper(_originalAccentFromWallpaper);
        }

        base.OnClosed(e);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private static void RgbToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        v = max;
        s = max <= 0 ? 0 : delta / max;
        if (delta <= 0) { h = 0; return; }
        if (max == r) h = 60 * (((g - b) / delta) % 6);
        else if (max == g) h = 60 * (((b - r) / delta) + 2);
        else h = 60 * (((r - g) / delta) + 4);
        if (h < 0) h += 360;
    }

    private static Color HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        (double r1, double g1, double b1) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb(
            (byte)Math.Round(Math.Clamp((r1 + m) * 255, 0, 255)),
            (byte)Math.Round(Math.Clamp((g1 + m) * 255, 0, 255)),
            (byte)Math.Round(Math.Clamp((b1 + m) * 255, 0, 255)));
    }
}
