using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TimeWidget.Models;

namespace TimeWidget.Services;

/// <summary>Wallpaper-backed frosted backgrounds; content opacity is never changed.</summary>
public static class WidgetAppearanceService
{
    private static readonly Lazy<Task<BitmapSource?>> Wallpaper = new(LoadBlurredWallpaperAsync);
    private static readonly Brush DirectionalBorder = CreateDirectionalBorder();
    private static bool _initialized;
    private static DispatcherTimer? _wallpaperAccentTimer;
    private static int _wallpaperRefreshVersion;
    private static bool _wallpaperRefreshInFlight;

    public static Color CurrentAccentColor { get; private set; } = Color.FromRgb(0xFF, 0x4A, 0x3D);
    public static bool CurrentAccentFromWallpaper { get; private set; }
    public static string CurrentDisplayFontPreset { get; private set; } = "SpotifyMix";

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        ApplySavedThemePreferences();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
    }

    public static void ApplySavedThemePreferences()
    {
        try
        {
            var settings = SettingsStore.Load();

            if (!string.IsNullOrWhiteSpace(settings.AccentColorHex))
            {
                try
                {
                    Color savedColor = (Color)ColorConverter.ConvertFromString(settings.AccentColorHex);
                    ApplyAccentColor(savedColor);
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(settings.DisplayFontPreset))
            {
                ApplyDisplayFont(settings.DisplayFontPreset);
            }

            SetAccentFromWallpaper(settings.AccentFromWallpaper);
            if (CurrentAccentFromWallpaper)
            {
                _ = RefreshAccentFromWallpaperAsync();
            }
        }
        catch { }
    }

    internal static void SetAccentFromWallpaper(bool enabled)
    {
        if (CurrentAccentFromWallpaper != enabled)
        {
            _wallpaperRefreshVersion++;
        }

        CurrentAccentFromWallpaper = enabled;
        UpdateWallpaperAccentTimer();
    }

    internal static async Task<Cam16ColorScheme?> ExtractWallpaperSchemeAsync()
    {
        try
        {
            return await Task.Run<Cam16ColorScheme?>(() =>
            {
                string? wallpaperPath = ResolveCurrentWallpaperPath();
                if (string.IsNullOrWhiteSpace(wallpaperPath))
                {
                    return null;
                }

                BitmapImage image = new();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 384;
                image.UriSource = new Uri(wallpaperPath, UriKind.Absolute);
                image.EndInit();
                image.Freeze();

                return ColorHarmonyService.ExtractCam16Scheme(image, isWallpaper: true);
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Wallpaper accent extraction failed: {ex.Message}");
            return null;
        }
    }

    private static async Task RefreshAccentFromWallpaperAsync()
    {
        if (!CurrentAccentFromWallpaper || _wallpaperRefreshInFlight)
        {
            return;
        }

        int version = _wallpaperRefreshVersion;
        _wallpaperRefreshInFlight = true;
        try
        {
            Cam16ColorScheme? scheme = await ExtractWallpaperSchemeAsync();
            if (scheme is not null && version == _wallpaperRefreshVersion)
            {
                SaveAccentPreferences(scheme.PrimaryAccent, fromWallpaper: true);
            }
        }
        finally
        {
            _wallpaperRefreshInFlight = false;
        }
    }

    private static void UpdateWallpaperAccentTimer()
    {
        if (Application.Current?.Dispatcher is null || Application.Current.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        void SyncTimer()
        {
            if (CurrentAccentFromWallpaper)
            {
                if (_wallpaperAccentTimer is null)
                {
                    _wallpaperAccentTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMinutes(5)
                    };
                    _wallpaperAccentTimer.Tick += async (_, _) =>
                    {
                        if (CurrentAccentFromWallpaper)
                        {
                            await RefreshAccentFromWallpaperAsync();
                        }
                    };
                }

                if (!_wallpaperAccentTimer.IsEnabled)
                {
                    _wallpaperAccentTimer.Start();
                }
            }
            else
            {
                _wallpaperAccentTimer?.Stop();
            }
        }

        if (Application.Current.Dispatcher.CheckAccess())
        {
            SyncTimer();
        }
        else
        {
            Application.Current.Dispatcher.BeginInvoke((Action)SyncTimer);
        }
    }

    private static string? ResolveCurrentWallpaperPath()
    {
        StringBuilder path = new(32768);
        SystemParametersInfo(0x73, (uint)path.Capacity, path, 0);
        string wallpaperPath = path.ToString();
        if (!File.Exists(wallpaperPath))
        {
            wallpaperPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        }

        return File.Exists(wallpaperPath) ? wallpaperPath : null;
    }

    public static void ApplyAccentColor(Color color)
    {
        Color solid = Color.FromRgb(color.R, color.G, color.B);
        CurrentAccentColor = solid;
        if (Application.Current is null) return;

        Color hover = Color.FromRgb(
            (byte)Math.Min(255, solid.R + 22),
            (byte)Math.Min(255, solid.G + 22),
            (byte)Math.Min(255, solid.B + 22));
        Color soft = Color.FromArgb(0x33, solid.R, solid.G, solid.B);
        Color stroke = Color.FromArgb(0x99, solid.R, solid.G, solid.B);
        ColorHarmonyService.RgbToHct(solid.R, solid.G, solid.B, out double hue, out double chroma, out double tone);
        Color lightText = ColorHarmonyService.HctToColor(
            hue, chroma * 0.78, Math.Clamp(tone + 8.0, 78.0, 86.0));
        Color darkForeground = ColorHarmonyService.DarkOnAccentColor;
        Color lightForeground = ColorHarmonyService.LightOnAccentColor;
        Color onAccent = ColorHarmonyService.ComputeContrastRatio(darkForeground, solid)
            >= ColorHarmonyService.ComputeContrastRatio(lightForeground, solid) ? darkForeground : lightForeground;

        UpdateResourceBrush("AccentBrush", solid);
        UpdateResourceBrush("AccentBackground", solid);
        UpdateResourceBrush("TodayAccent", solid);
        UpdateResourceBrush("RedAccent", solid);
        UpdateResourceBrush("AlbumAccent", solid);
        UpdateResourceBrush("AccentHoverBrush", hover);
        UpdateResourceBrush("AccentSoftBrush", soft);
        UpdateResourceBrush("SelectedBackground", soft);
        UpdateResourceBrush("AccentStrokeBrush", stroke);
        UpdateResourceBrush("AccentText", lightText);
        UpdateResourceBrush("OnAccentText", onAccent);

        if (Application.Current.TryFindResource("AccentGlow") is DropShadowEffect)
        {
            DropShadowEffect glow = new() { BlurRadius = 16, ShadowDepth = 0, Opacity = 0.55, Color = solid };
            glow.Freeze();
            Application.Current.Resources["AccentGlow"] = glow;
        }
    }

    internal static void SaveAccentPreferences(Color color, bool fromWallpaper)
    {
        ApplyAccentColor(color);
        SetAccentFromWallpaper(fromWallpaper);
        string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        SettingsStore.Update(s =>
        {
            s.AccentColorHex = hex;
            s.AccentFromWallpaper = fromWallpaper;
        });
    }

    private static readonly HashSet<string> InstalledSystemFonts =
        new(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, FontFamily> LoadedEmbeddedFonts = new(StringComparer.OrdinalIgnoreCase);

    private static FontFamily ResolveEmbeddedFont(string fileName, string fallback)
    {
        if (LoadedEmbeddedFonts.TryGetValue(fileName, out FontFamily? cached)) return cached;

        string resName = $"TimeWidget.Assets.Fonts.{fileName}";
        foreach (string fontDir in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeWidget", "Fonts"),
            Path.Combine(Path.GetTempPath(), "TimeWidget", "Fonts"),
            Path.Combine(AppContext.BaseDirectory, "Fonts")
        })
        {
            try
            {
                Directory.CreateDirectory(fontDir);
                string targetPath = Path.Combine(fontDir, fileName);

                if (!File.Exists(targetPath) || new FileInfo(targetPath).Length == 0)
                {
                    using Stream? src = typeof(WidgetAppearanceService).Assembly.GetManifestResourceStream(resName);
                    if (src is null) break;
                    using FileStream dst = File.Create(targetPath);
                    src.CopyTo(dst);
                }

                FontFamily? ff = Fonts.GetFontFamilies(targetPath).FirstOrDefault();
                if (ff is not null)
                {
                    LoadedEmbeddedFonts[fileName] = ff;
                    return ff;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Embedded font load attempt failed ({fontDir}): {ex.Message}");
            }
        }

        return new FontFamily(fallback);
    }

    public static void ApplyDisplayFont(string preset)
    {
        if (Application.Current is null) return;
        string normalized = preset switch
        {
            "Montserrat" => "Montserrat",
            "Futura" => "Futura",
            "DIN" => "DIN",
            _ => "SpotifyMix"
        };
        CurrentDisplayFontPreset = normalized;

        FontFamily family = normalized switch
        {
            "SpotifyMix" => InstalledSystemFonts.Contains("Spotify Mix")
                ? new FontFamily("Spotify Mix")
                : ResolveEmbeddedFont("JetBrainsMono-Bold.ttf", "Bahnschrift, Segoe UI"),
            "Montserrat" => ResolveEmbeddedFont("Montserrat-Bold.ttf", "Bahnschrift, Segoe UI"),
            "Futura" => InstalledSystemFonts.Contains("Futura")
                ? new FontFamily("Futura")
                : ResolveEmbeddedFont("Jost-Bold.ttf", "Bahnschrift, Segoe UI"),
            "DIN" => new FontFamily("DIN Alternate, DIN Pro, Bahnschrift, Segoe UI"),
            _ => ResolveEmbeddedFont("JetBrainsMono-Bold.ttf", "Bahnschrift, Segoe UI")
        };

        Application.Current.Resources["DisplayFont"] = family;
    }

    public static void SaveDisplayFont(string preset)
    {
        ApplyDisplayFont(preset);
        SettingsStore.Update(s => s.DisplayFontPreset = CurrentDisplayFontPreset);
    }

    private static void UpdateResourceBrush(string key, Color color)
    {
        if (Application.Current is null) return;
        SolidColorBrush brush = new(color);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !ReferenceEquals(e.OriginalSource, window)) return;
        string key = window.GetType().Name;
        if ((key != nameof(MainWindow) && !key.EndsWith("WidgetWindow", StringComparison.Ordinal))
            || window.Content is not Border border) return;
        border.BorderBrush = DirectionalBorder;
        if (Application.Current.TryFindResource("CardShadow") is Effect shadow) border.Effect = shadow;
        WindowSnapService.AttachLiveMagneticSnap(window, border);
        if (key != nameof(MediaWidgetWindow))
        {
            _ = new Appearance(window, border, key);
            AttachCustomizationMenu(window, border, key);
        }
        else if (window.ContextMenu is not null)
        {
            window.ContextMenu.Items.Add(new Separator());
            AttachCustomizationMenu(window, border, key);
        }
    }

    private static void AttachCustomizationMenu(Window window, Border border, string key)
    {
        window.ContextMenu ??= new ContextMenu();
        var scaleController = new MiniScaleController(window, border, key);
        window.ContextMenu.Items.Add(scaleController.BuildMenu());

        MenuItem accentItem = new() { Header = "强调色设置…", Icon = "\uE790" };
        accentItem.Click += (_, _) =>
        {
            AccentColorDialog dialog = new(CurrentAccentColor) { Owner = window };
            dialog.ShowDialog();
        };
        window.ContextMenu.Items.Add(accentItem);

        MenuItem fontMenu = new() { Header = "数字字体", Icon = "\uE8D2" };
        MenuItem spotifyItem = new() { Header = "Spotify Mix / 斜杠0 粗体", IsCheckable = true };
        MenuItem montItem = new() { Header = "Montserrat Bold", IsCheckable = true };
        MenuItem futuraItem = new() { Header = "Futura / Jost Bold", IsCheckable = true };
        MenuItem dinItem = new() { Header = "DIN Bold", IsCheckable = true };

        void SyncFontChecks()
        {
            spotifyItem.IsChecked = CurrentDisplayFontPreset == "SpotifyMix";
            montItem.IsChecked = CurrentDisplayFontPreset == "Montserrat";
            futuraItem.IsChecked = CurrentDisplayFontPreset == "Futura";
            dinItem.IsChecked = CurrentDisplayFontPreset == "DIN";
        }

        fontMenu.SubmenuOpened += (_, _) => SyncFontChecks();
        spotifyItem.Click += (_, _) => { SaveDisplayFont("SpotifyMix"); SyncFontChecks(); };
        montItem.Click += (_, _) => { SaveDisplayFont("Montserrat"); SyncFontChecks(); };
        futuraItem.Click += (_, _) => { SaveDisplayFont("Futura"); SyncFontChecks(); };
        dinItem.Click += (_, _) => { SaveDisplayFont("DIN"); SyncFontChecks(); };
        fontMenu.Items.Add(spotifyItem);
        fontMenu.Items.Add(montItem);
        fontMenu.Items.Add(futuraItem);
        fontMenu.Items.Add(dinItem);
        SyncFontChecks();
        window.ContextMenu.Items.Add(fontMenu);
    }

    /// <summary>1D uniform scaling (100%, 2/3, 1/2) preserving all widget interactions and layout.</summary>
    private sealed class MiniScaleController
    {
        private const double ScaleFull = 1.0;
        private const double ScaleTwoThirds = 2.0 / 3.0;
        private const double ScaleHalf = 0.5;

        private readonly Window _window;
        private readonly Border _border;
        private readonly string _key;
        private readonly double _baseWidth;
        private readonly double _baseHeight;
        private readonly double _baseMinWidth;
        private readonly double _baseMinHeight;
        private readonly double _baseMaxWidth;
        private readonly double _baseMaxHeight;
        private double _currentScale = ScaleFull;

        private MenuItem? _fullItem;
        private MenuItem? _twoThirdsItem;
        private MenuItem? _halfItem;

        public MiniScaleController(Window window, Border border, string key)
        {
            _window = window;
            _border = border;
            _key = key;

            _baseWidth = window.Width > 0 && !double.IsNaN(window.Width) ? window.Width : window.ActualWidth;
            _baseHeight = window.Height > 0 && !double.IsNaN(window.Height) ? window.Height : window.ActualHeight;
            _baseMinWidth = window.MinWidth;
            _baseMinHeight = window.MinHeight;
            _baseMaxWidth = window.MaxWidth;
            _baseMaxHeight = window.MaxHeight;

            var settings = SettingsStore.Load();
            if (settings.WidgetScales is not null && settings.WidgetScales.TryGetValue(key, out double savedScale))
            {
                double snapped = SnapScale(savedScale);
                if (Math.Abs(snapped - ScaleFull) > 0.01)
                {
                    ApplyScale(snapped, save: false);
                }
            }
        }

        public MenuItem BuildMenu()
        {
            MenuItem menu = new() { Header = "迷你模式（尺寸缩放）", Icon = "\uE740" };
            _fullItem = new MenuItem { Header = "标准 (100%)", IsCheckable = true };
            _twoThirdsItem = new MenuItem { Header = "迷你 · 三分之二 (67%)", IsCheckable = true };
            _halfItem = new MenuItem { Header = "超迷你 · 二分之一 (50%)", IsCheckable = true };

            _fullItem.Click += (_, _) => ApplyScale(ScaleFull, save: true);
            _twoThirdsItem.Click += (_, _) => ApplyScale(ScaleTwoThirds, save: true);
            _halfItem.Click += (_, _) => ApplyScale(ScaleHalf, save: true);

            menu.Items.Add(_fullItem);
            menu.Items.Add(_twoThirdsItem);
            menu.Items.Add(_halfItem);
            SyncChecks();
            return menu;
        }

        private void ApplyScale(double scale, bool save)
        {
            _currentScale = SnapScale(scale);
            _border.LayoutTransform = Math.Abs(_currentScale - ScaleFull) < 0.001
                ? Transform.Identity
                : new ScaleTransform(_currentScale, _currentScale);

            double targetW = Math.Round(_baseWidth * _currentScale);
            double targetH = Math.Round(_baseHeight * _currentScale);

            // Allow shrinking below the unscaled MinWidth/MinHeight set by window Loaded handlers.
            _window.MinWidth = _baseMinWidth > 0 ? Math.Min(targetW, Math.Round(_baseMinWidth * _currentScale)) : Math.Min(targetW, 120);
            _window.MinHeight = _baseMinHeight > 0 ? Math.Min(targetH, Math.Round(_baseMinHeight * _currentScale)) : Math.Min(targetH, 70);
            if (!double.IsInfinity(_baseMaxWidth)) _window.MaxWidth = Math.Round(_baseMaxWidth * _currentScale);
            if (!double.IsInfinity(_baseMaxHeight)) _window.MaxHeight = Math.Round(_baseMaxHeight * _currentScale);

            _window.Width = targetW;
            _window.Height = targetH;

            SyncChecks();

            if (save)
            {
                SettingsStore.Update(s =>
                {
                    s.WidgetScales ??= new();
                    if (Math.Abs(_currentScale - ScaleFull) < 0.001) s.WidgetScales.Remove(_key);
                    else s.WidgetScales[_key] = _currentScale;
                });
            }
        }

        private void SyncChecks()
        {
            if (_fullItem is null || _twoThirdsItem is null || _halfItem is null) return;
            _fullItem.IsChecked = Math.Abs(_currentScale - ScaleFull) < 0.02;
            _twoThirdsItem.IsChecked = Math.Abs(_currentScale - ScaleTwoThirds) < 0.02;
            _halfItem.IsChecked = Math.Abs(_currentScale - ScaleHalf) < 0.02;
        }

        private static double SnapScale(double value)
        {
            if (value <= 0.58) return ScaleHalf;
            if (value <= 0.84) return ScaleTwoThirds;
            return ScaleFull;
        }
    }

    private static Brush CreateDirectionalBorder()
    {
        // Specular rim: light enters at the upper-right corner and fades toward the lower-left.
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(1, 0),
            EndPoint = new Point(0, 1),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF), 0),
                new(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF), 0.3),
                new(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 0.65),
                new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 1)
            }
        };
        brush.Freeze();
        return brush;
    }

    // Inner light: a soft radial bloom from the lit corner plus a faint top sheen.
    private static readonly Brush CornerGlow = Frozen(new RadialGradientBrush
    {
        Center = new Point(0.9, 0),
        GradientOrigin = new Point(0.9, 0),
        RadiusX = 0.85,
        RadiusY = 0.9,
        GradientStops = new GradientStopCollection
        {
            new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), 0),
            new(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 0.5),
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1)
        }
    });

    private static readonly Brush TopSheen = Frozen(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 1),
        GradientStops = new GradientStopCollection
        {
            new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0),
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.45),
            new(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.75),
            new(Color.FromArgb(0x14, 0x00, 0x00, 0x00), 1)
        }
    });

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static readonly Color TintColor = Color.FromRgb(0x10, 0x12, 0x18);

    private sealed class Appearance
    {
        private readonly Window _window;
        private readonly Border _border;
        private readonly string _key;
        private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private readonly SolidColorBrush _tint = new(TintColor);
        private BitmapSource? _wallpaper;
        private LiveWidgetBackdrop? _liveBackdrop;
        private readonly MenuItem _liveBlurItem;
        private double _opacity;
        private bool _closed;
        private bool _applying;
        private DrawingBrush? _currentBackground;
        private readonly DependencyPropertyDescriptor _backgroundDescriptor =
            DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border));

        public Appearance(Window window, Border border, string key)
        {
            _window = window;
            _border = border;
            _key = key;
            var settings = SettingsStore.Load();
            var saved = settings.BackgroundOpacities;
            _opacity = saved is not null && saved.TryGetValue(key, out double value) && double.IsFinite(value)
                ? Math.Clamp(value, 0, 100) : 45;
            Slider slider = new() { Minimum = 0, Maximum = 100, Value = _opacity, Width = 200,
                TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true };
            TextBlock caption = new()
            {
                Text = "着色强度",
                Foreground = Application.Current?.TryFindResource("TextSecondaryBrush") as Brush
                    ?? new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)),
                FontSize = 12
            };
            TextBlock label = new()
            {
                Text = $"{_opacity:0}%",
                FontFamily = Application.Current?.TryFindResource("DisplayFont") as FontFamily
                    ?? new FontFamily("Bahnschrift, Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid labelRow = new() { Margin = new Thickness(0, 0, 0, 6) };
            labelRow.Children.Add(caption);
            labelRow.Children.Add(label);
            StackPanel panel = new() { Margin = new Thickness(0, 4, 0, 4) };
            panel.Children.Add(labelRow);
            panel.Children.Add(slider);
            MenuItem item = new() { Header = "背景不透明度", Icon = "\uE790" };
            item.Items.Add(new MenuItem { Header = panel, StaysOpenOnClick = true, Cursor = System.Windows.Input.Cursors.Arrow });
            window.ContextMenu ??= new ContextMenu();
            window.ContextMenu.Items.Add(new Separator());
            window.ContextMenu.Items.Add(item);
            _liveBlurItem = new MenuItem { Header = "实时背景模糊", IsCheckable = true };
            window.ContextMenu.Items.Add(_liveBlurItem);
            _liveBlurItem.Click += (_, _) =>
            {
                SetLiveBlur(_liveBlurItem.IsChecked);
                Save();
            };
            slider.ValueChanged += (_, _) =>
            {
                _opacity = slider.Value;
                label.Text = $"{_opacity:0}%";
                UpdateTint();
            };
            item.SubmenuClosed += (_, _) => Save();
            window.LocationChanged += OnGeometryChanged;
            window.SizeChanged += OnGeometryChanged;
            window.Closed += OnClosed;
            _backgroundDescriptor.AddValueChanged(border, OnBackgroundChanged);
            _debounce.Tick += (_, _) => { _debounce.Stop(); Apply(); };
            SetLiveBlur(settings.DisabledLiveBlurWidgets?.Contains(key) != true);
            _ = LoadAsync();
        }

        private void SetLiveBlur(bool enabled)
        {
            _liveBlurItem.ToolTip = null;
            if (enabled && _liveBackdrop is null)
            {
                try { _liveBackdrop = new LiveWidgetBackdrop(_window, _border); }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Live background blur unavailable: {ex.Message}");
                    _liveBlurItem.ToolTip = "当前系统不支持实时模糊，已改用壁纸模糊。";
                }
            }
            else if (!enabled)
            {
                _liveBackdrop?.Dispose();
                _liveBackdrop = null;
            }
            _liveBlurItem.IsChecked = _liveBackdrop is not null;
            Apply();
        }

        private void UpdateTint()
        {
            // Keep the layered foreground hit-testable even when the tint slider is at zero.
            int alpha = (int)Math.Round(255 * _opacity / 100);
            if (_liveBackdrop is not null) alpha = Math.Max(1, alpha);
            _tint.Color = Color.FromArgb((byte)alpha, TintColor.R, TintColor.G, TintColor.B);
        }

        private async Task LoadAsync()
        {
            _wallpaper = await Wallpaper.Value;
            if (!_closed) Apply();
        }

        private void OnGeometryChanged(object? sender, EventArgs e)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        private void OnBackgroundChanged(object? sender, EventArgs e)
        {
            // Timer completion flashes must not replace the frosted backing with an opaque brush.
            if (!_applying && !_closed
                && !ReferenceEquals(_border.Background, _currentBackground)) Apply();
        }

        private void Apply()
        {
            if (_closed || _border.ActualWidth <= 0 || _border.ActualHeight <= 0) return;
            Rect bounds = new(0, 0, _border.ActualWidth, _border.ActualHeight);
            DrawingGroup drawing = new();
            using (var dc = drawing.Open())
            {
                if (_liveBackdrop is null)
                    dc.DrawRectangle(new SolidColorBrush(TintColor), null, bounds);
                if (_liveBackdrop is null && _wallpaper is not null)
                {
                    Point offset = _border.TranslatePoint(new Point(), _window);
                    ImageBrush wallpaper = new(_wallpaper)
                    {
                        Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                        Viewbox = new Rect(
                            (_window.Left + offset.X - SystemParameters.VirtualScreenLeft) / SystemParameters.VirtualScreenWidth,
                            (_window.Top + offset.Y - SystemParameters.VirtualScreenTop) / SystemParameters.VirtualScreenHeight,
                            bounds.Width / SystemParameters.VirtualScreenWidth,
                            bounds.Height / SystemParameters.VirtualScreenHeight)
                    };
                    dc.DrawRectangle(wallpaper, null, bounds);
                }
                UpdateTint();
                dc.DrawRectangle(_tint, null, bounds);
                dc.DrawRectangle(CornerGlow, null, bounds);
                dc.DrawRectangle(TopSheen, null, bounds);
            }
            _applying = true;
            try
            {
                _currentBackground = new DrawingBrush(drawing) { Stretch = Stretch.Fill };
                _border.Background = _currentBackground;
            }
            finally { _applying = false; }
        }

        private void Save()
        {
            SettingsStore.Update(s =>
            {
                s.BackgroundOpacities ??= new();
                s.BackgroundOpacities[_key] = _opacity;
                s.LiveBlurWidgets ??= new();
                s.DisabledLiveBlurWidgets ??= new();
                if (_liveBackdrop is not null)
                {
                    s.LiveBlurWidgets.Add(_key);
                    s.DisabledLiveBlurWidgets.Remove(_key);
                }
                else
                {
                    s.LiveBlurWidgets.Remove(_key);
                    s.DisabledLiveBlurWidgets.Add(_key);
                }
            });
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _closed = true;
            _debounce.Stop();
            _window.LocationChanged -= OnGeometryChanged;
            _window.SizeChanged -= OnGeometryChanged;
            _window.Closed -= OnClosed;
            _backgroundDescriptor.RemoveValueChanged(_border, OnBackgroundChanged);
            Save();
            _liveBackdrop?.Dispose();
        }
    }

    private static Task<BitmapSource?> LoadBlurredWallpaperAsync()
    {
        TaskCompletionSource<BitmapSource?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread worker = new(() =>
        {
            try
            {
                StringBuilder path = new(32768);
                SystemParametersInfo(0x73, (uint)path.Capacity, path, 0);
                string wallpaperPath = path.ToString();
                if (!File.Exists(wallpaperPath))
                    wallpaperPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                if (!File.Exists(wallpaperPath))
                {
                    result.SetResult(null);
                    return;
                }
                BitmapImage image = new();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 1536;
                image.UriSource = new Uri(wallpaperPath, UriKind.Absolute);
                image.EndInit();
                DrawingVisual visual = new() { Effect = new BlurEffect { Radius = 32, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality } };
                // Extend edges beyond the viewport so blur never introduces transparent seams.
                using (var dc = visual.RenderOpen())
                    dc.DrawImage(image, new Rect(-48, -48, image.PixelWidth + 96, image.PixelHeight + 96));
                RenderTargetBitmap blurred = new(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                blurred.Render(visual);
                blurred.Freeze();
                result.SetResult(blurred);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Wallpaper blur unavailable: {ex.Message}");
                result.TrySetResult(null);
            }
        }) { IsBackground = true, Name = "Widget wallpaper blur" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, StringBuilder value, uint flags);
}
