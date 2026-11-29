using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TimeWidget.Controls;

public sealed class HighlightedTextBlock : Control
{
    private static readonly SolidColorBrush DefaultHighlightBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0x4A, 0x3D));
    private static readonly SolidColorBrush DefaultForegroundBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

    static HighlightedTextBlock()
    {
        ForegroundProperty.OverrideMetadata(
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(DefaultForegroundBrush, OnTextVisualChanged));
        FontFamilyProperty.OverrideMetadata(
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(OnTextVisualChanged));
        FontSizeProperty.OverrideMetadata(
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(OnTextVisualChanged));
        FontWeightProperty.OverrideMetadata(
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(OnTextVisualChanged));
        FontStyleProperty.OverrideMetadata(
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(OnTextVisualChanged));
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure, OnTextVisualChanged));

    public static readonly DependencyProperty HighlightStartProperty =
        DependencyProperty.Register(
            nameof(HighlightStart),
            typeof(int),
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(0, OnTextVisualChanged));

    public static readonly DependencyProperty HighlightLengthProperty =
        DependencyProperty.Register(
            nameof(HighlightLength),
            typeof(int),
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(0, OnTextVisualChanged));

    public static readonly DependencyProperty HighlightBrushProperty =
        DependencyProperty.Register(
            nameof(HighlightBrush),
            typeof(Brush),
            typeof(HighlightedTextBlock),
            new FrameworkPropertyMetadata(DefaultHighlightBrush, OnTextVisualChanged));

    private readonly TextBlock _textBlock;

    public HighlightedTextBlock()
    {
        _textBlock = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetSlashedZero(_textBlock, true);
        Typography.SetStylisticSet5(_textBlock, true);
        AddVisualChild(_textBlock);
        AddLogicalChild(_textBlock);
        RebuildInlines();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public int HighlightStart
    {
        get => (int)GetValue(HighlightStartProperty);
        set => SetValue(HighlightStartProperty, value);
    }

    public int HighlightLength
    {
        get => (int)GetValue(HighlightLengthProperty);
        set => SetValue(HighlightLengthProperty, value);
    }

    public Brush HighlightBrush
    {
        get => (Brush)GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index)
    {
        if (index != 0) throw new ArgumentOutOfRangeException(nameof(index));
        return _textBlock;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _textBlock.Measure(constraint);
        return _textBlock.DesiredSize;
    }

    protected override Size ArrangeOverride(Size arrangeBounds)
    {
        double y = Math.Max(0, (arrangeBounds.Height - _textBlock.DesiredSize.Height) / 2);
        _textBlock.Arrange(new Rect(0, y, arrangeBounds.Width, _textBlock.DesiredSize.Height));
        return arrangeBounds;
    }

    private void RebuildInlines()
    {
        _textBlock.FontFamily = FontFamily;
        _textBlock.FontSize = FontSize;
        _textBlock.FontWeight = FontWeight;
        _textBlock.FontStyle = FontStyle;
        _textBlock.Foreground = Foreground;
        _textBlock.Inlines.Clear();

        string text = Text ?? string.Empty;
        if (text.Length == 0) return;

        int start = Math.Clamp(HighlightStart, 0, text.Length);
        int length = Math.Clamp(HighlightLength, 0, text.Length - start);

        if (length == 0)
        {
            _textBlock.Inlines.Add(new Run(text));
            return;
        }

        if (start > 0)
            _textBlock.Inlines.Add(new Run(text[..start]));

        _textBlock.Inlines.Add(new Run(text.Substring(start, length)) { Foreground = HighlightBrush });

        if (start + length < text.Length)
            _textBlock.Inlines.Add(new Run(text[(start + length)..]));
    }

    private static void OnTextVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((HighlightedTextBlock)d).RebuildInlines();
    }
}
