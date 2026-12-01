using System.Windows;
using System.Windows.Media;

namespace TimeWidget.Controls;

public sealed class SpectrumBarsControl : FrameworkElement
{
    public static readonly DependencyProperty HeightMultiplierProperty =
        DependencyProperty.Register(
            nameof(HeightMultiplier),
            typeof(double),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender,
                null, (_, value) => double.IsFinite((double)value) ? Math.Clamp((double)value, 0.2, 5.0) : 1.0));

    public double HeightMultiplier
    {
        get => (double)GetValue(HeightMultiplierProperty);
        set => SetValue(HeightMultiplierProperty, value);
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(
            nameof(Values),
            typeof(double[]),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(Array.Empty<double>(), OnValuesChanged));

    private static readonly Brush DefaultBarBrush = CreateDefaultBarBrush();
    private static readonly Brush DarkWellFillBrush = CreateFrozenBrush(Color.FromArgb(0x3E, 0x08, 0x0A, 0x10));
    private static readonly Pen DarkWellBorderPen = CreateFrozenPen(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0.75);
    private static readonly Brush BarShadowBrush = CreateFrozenBrush(Color.FromArgb(0x5A, 0x04, 0x06, 0x0C));
    private static readonly Pen BarOutlinePen = CreateFrozenPen(Color.FromArgb(0x48, 0x05, 0x07, 0x0D), 0.65);

    public static readonly DependencyProperty BarBrushProperty =
        DependencyProperty.Register(
            nameof(BarBrush),
            typeof(Brush),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(
                DefaultBarBrush,
                FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(
            nameof(AccentColor),
            typeof(Color?),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnColorPropertyChanged));

    public static readonly DependencyProperty SecondaryColorProperty =
        DependencyProperty.Register(
            nameof(SecondaryColor),
            typeof(Color?),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnColorPropertyChanged));

    public static readonly DependencyProperty EnableDarkWellProperty =
        DependencyProperty.Register(
            nameof(EnableDarkWell),
            typeof(bool),
            typeof(SpectrumBarsControl),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.AffectsRender));

    public double[] Values
    {
        get => (double[])GetValue(ValuesProperty);
        set
        {
            SetValue(ValuesProperty, value);
            InvalidateVisual();
        }
    }

    public Brush BarBrush
    {
        get => (Brush)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public Color? AccentColor
    {
        get => (Color?)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public Color? SecondaryColor
    {
        get => (Color?)GetValue(SecondaryColorProperty);
        set => SetValue(SecondaryColorProperty, value);
    }

    public bool EnableDarkWell
    {
        get => (bool)GetValue(EnableDarkWellProperty);
        set => SetValue(EnableDarkWellProperty, value);
    }

    private Brush? _cachedHeightBrush;
    private double _cachedHeight = -1;
    private Color _cachedBaseColor;
    private Color _cachedSecondaryColor;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        double padX = EnableDarkWell ? 5.0 : 0.0;
        double padY = EnableDarkWell ? 3.0 : 0.0;
        if (EnableDarkWell)
        {
            drawingContext.DrawRoundedRectangle(
                DarkWellFillBrush,
                DarkWellBorderPen,
                new Rect(0, 0, ActualWidth, ActualHeight),
                8,
                8);
        }

        double innerWidth = Math.Max(4, ActualWidth - padX * 2);
        double innerHeight = Math.Max(4, ActualHeight - padY * 2);

        double[] values = Values;
        int count = values.Length == 0 ? 32 : values.Length;
        double gap = 3;
        double barWidth = Math.Max(2, (innerWidth - gap * (count - 1)) / count);
        double radius = Math.Min(barWidth / 2, 2.5);
        Brush fillBrush = ResolveBarBrush(ActualHeight);

        for (int i = 0; i < count; i++)
        {
            double sample = i < values.Length && double.IsFinite(values[i]) ? values[i] : 0;
            double value = Math.Clamp(sample * HeightMultiplier, 0, 1);
            double barHeight = Math.Min(innerHeight, Math.Max(2, innerHeight * value));
            double x = padX + i * (barWidth + gap);
            double y = padY + (innerHeight - barHeight);

            // Soft dark drop-outline separation so bright peaks stay sharp on high-key covers.
            double shadowHeight = Math.Min(innerHeight - (y - padY), barHeight + 0.9);
            drawingContext.DrawRoundedRectangle(
                BarShadowBrush,
                null,
                new Rect(x - 0.35, y + 0.85, barWidth + 0.7, shadowHeight),
                radius,
                radius);

            drawingContext.DrawRoundedRectangle(
                fillBrush,
                BarOutlinePen,
                new Rect(x, y, barWidth, barHeight),
                radius,
                radius);
        }
    }

    private Brush ResolveBarBrush(double height)
    {
        if (!ReferenceEquals(BarBrush, DefaultBarBrush))
        {
            return BarBrush ?? DefaultBarBrush;
        }

        Color baseColor = AccentColor ?? Services.WidgetAppearanceService.CurrentAccentColor;
        Color secondaryColor = SecondaryColor ?? DeriveSecondaryFallback(baseColor);

        if (_cachedHeightBrush is null
            || Math.Abs(_cachedHeight - height) > 0.5
            || _cachedBaseColor != baseColor
            || _cachedSecondaryColor != secondaryColor)
        {
            Color bottom = Color.FromArgb(0xE2, secondaryColor.R, secondaryColor.G, secondaryColor.B);
            Color mid = Color.FromArgb(0xFF, baseColor.R, baseColor.G, baseColor.B);
            Color upper = BlendTowardWhite(baseColor, 0.58, 0xFC);
            Color topWhite = Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFF);

            LinearGradientBrush gradient = new()
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, height),
                EndPoint = new Point(0, 0)
            };
            gradient.GradientStops.Add(new GradientStop(bottom, 0.0));
            gradient.GradientStops.Add(new GradientStop(mid, 0.48));
            gradient.GradientStops.Add(new GradientStop(upper, 0.78));
            gradient.GradientStops.Add(new GradientStop(topWhite, 1.0));
            gradient.Freeze();

            _cachedHeightBrush = gradient;
            _cachedHeight = height;
            _cachedBaseColor = baseColor;
            _cachedSecondaryColor = secondaryColor;
        }

        return _cachedHeightBrush;
    }

    private static Color DeriveSecondaryFallback(Color baseColor)
    {
        Services.ColorHarmonyService.RgbToHct(baseColor.R, baseColor.G, baseColor.B, out double h, out double c, out double t);
        return Services.ColorHarmonyService.HctToColor(
            (h + 26.0) % 360.0,
            Math.Clamp(c * 0.94, 24.0, 82.0),
            Math.Clamp(t - 12.0, 54.0, 64.0));
    }

    private static Color BlendTowardWhite(Color color, double amount, byte alpha)
    {
        byte r = (byte)Math.Clamp(Math.Round(color.R + (255 - color.R) * amount), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(color.G + (255 - color.G) * amount), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(color.B + (255 - color.B) * amount), 0, 255);
        return Color.FromArgb(alpha, r, g, b);
    }

    private static Brush CreateDefaultBarBrush()
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(0, 1),
            EndPoint = new Point(0, 0)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xE2, 0xD8, 0x35, 0x52), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0x4A, 0x3D), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFF), 1.0));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        Pen pen = new(CreateFrozenBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static void OnColorPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var control = (SpectrumBarsControl)dependencyObject;
        control._cachedHeightBrush = null;
        control.InvalidateVisual();
    }

    private static void OnValuesChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        ((SpectrumBarsControl)dependencyObject).InvalidateVisual();
    }
}
