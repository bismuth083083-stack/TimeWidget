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
                OnAccentColorChanged));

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

    private Brush? _cachedHeightBrush;
    private double _cachedHeight = -1;
    private Color _cachedBaseColor;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        double[] values = Values;
        int count = values.Length == 0 ? 32 : values.Length;
        double gap = 3;
        double barWidth = Math.Max(2, (ActualWidth - gap * (count - 1)) / count);
        double radius = Math.Min(barWidth / 2, 2.5);
        Brush fillBrush = ResolveBarBrush(ActualHeight);

        for (int i = 0; i < count; i++)
        {
            double sample = i < values.Length && double.IsFinite(values[i]) ? values[i] : 0;
            double value = Math.Clamp(sample * HeightMultiplier, 0, 1);
            double barHeight = Math.Min(ActualHeight, Math.Max(2, ActualHeight * value));
            double x = i * (barWidth + gap);
            double y = ActualHeight - barHeight;
            drawingContext.DrawRoundedRectangle(fillBrush, null, new Rect(x, y, barWidth, barHeight), radius, radius);
        }
    }

    private Brush ResolveBarBrush(double height)
    {
        if (!ReferenceEquals(BarBrush, DefaultBarBrush))
        {
            return BarBrush ?? DefaultBarBrush;
        }

        Color baseColor = AccentColor ?? Services.WidgetAppearanceService.CurrentAccentColor;
        if (_cachedHeightBrush is null
            || Math.Abs(_cachedHeight - height) > 0.5
            || _cachedBaseColor != baseColor)
        {
            Color bottom = Color.FromArgb(0xB8, baseColor.R, baseColor.G, baseColor.B);
            Color mid = BlendTowardWhite(baseColor, 0.24, 0xF0);
            Color upper = BlendTowardWhite(baseColor, 0.65, 0xFA);
            Color topWhite = Color.FromArgb(0xFF, 0xF7, 0xF9, 0xFC);

            LinearGradientBrush gradient = new()
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, height),
                EndPoint = new Point(0, 0)
            };
            gradient.GradientStops.Add(new GradientStop(bottom, 0.0));
            gradient.GradientStops.Add(new GradientStop(mid, 0.45));
            gradient.GradientStops.Add(new GradientStop(upper, 0.78));
            gradient.GradientStops.Add(new GradientStop(topWhite, 1.0));
            gradient.Freeze();
            _cachedHeightBrush = gradient;
            _cachedHeight = height;
            _cachedBaseColor = baseColor;
        }

        return _cachedHeightBrush;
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
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 0xFF, 0x4A, 0x3D), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, 0xFF, 0x76, 0x6C), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xF7, 0xF9, 0xFC), 1.0));
        brush.Freeze();
        return brush;
    }

    private static void OnAccentColorChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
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
