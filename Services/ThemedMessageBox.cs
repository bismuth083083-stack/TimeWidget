using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TimeWidget.Services;

/// <summary>
/// Drop-in replacement for <see cref="MessageBox"/> that matches the app's dark glass theme
/// instead of showing the stock Win32 dialog.
/// </summary>
public static class ThemedMessageBox
{
    public static MessageBoxResult Show(Window? owner, string message, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        MessageBoxResult result = buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel
            ? MessageBoxResult.No
            : MessageBoxResult.OK;
        if (buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel) result = MessageBoxResult.Cancel;

        Window dialog = new()
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            WindowStartupLocation = owner is not null && owner.IsVisible
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen
        };
        if (owner is not null && owner.IsVisible) dialog.Owner = owner;

        Border card = new()
        {
            Style = (Style)Application.Current.FindResource("WidgetCard"),
            Padding = new Thickness(22, 20, 22, 18)
        };
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) dialog.DragMove();
        };

        Grid layout = new();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: accent marker + glyph + title.
        StackPanel header = new() { Orientation = Orientation.Horizontal };
        header.Children.Add(new Border { Style = (Style)Application.Current.FindResource("AccentMarker") });
        string? glyph = image switch
        {
            MessageBoxImage.Question => "\uE9CE",
            MessageBoxImage.Warning => "\uE7BA",
            MessageBoxImage.Error => "\uEA39",
            MessageBoxImage.Information => "\uE946",
            _ => null
        };
        if (glyph is not null)
        {
            header.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = 16,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource(
                    image is MessageBoxImage.Warning or MessageBoxImage.Error ? "AccentBrush" : "TextSecondaryBrush")
            });
        }
        header.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.FindResource("WidgetTitleText"),
            FontSize = 17,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        layout.Children.Add(header);

        TextBlock body = new()
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 20),
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont"),
            FontSize = 13.5,
            LineHeight = 21,
            Foreground = (Brush)Application.Current.FindResource("TextSecondaryBrush")
        };
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        StackPanel actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(actions, 2);
        layout.Children.Add(actions);

        void AddButton(string text, MessageBoxResult value, bool primary, bool isCancel)
        {
            Button button = new()
            {
                Content = text,
                MinWidth = 84,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = primary,
                IsCancel = isCancel
            };
            if (primary) button.Style = (Style)Application.Current.FindResource("AccentButtonStyle");
            button.Click += (_, _) =>
            {
                result = value;
                dialog.Close();
            };
            actions.Children.Add(button);
        }

        switch (buttons)
        {
            case MessageBoxButton.YesNo:
                AddButton("否", MessageBoxResult.No, false, true);
                AddButton("是", MessageBoxResult.Yes, true, false);
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("取消", MessageBoxResult.Cancel, false, true);
                AddButton("否", MessageBoxResult.No, false, false);
                AddButton("是", MessageBoxResult.Yes, true, false);
                break;
            case MessageBoxButton.OKCancel:
                AddButton("取消", MessageBoxResult.Cancel, false, true);
                AddButton("确定", MessageBoxResult.OK, true, false);
                break;
            default:
                AddButton("确定", MessageBoxResult.OK, true, true);
                break;
        }

        card.Child = layout;
        dialog.Content = card;
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
        };

        // Subtle HyperOS-like entrance: fade + scale from 96%.
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        ScaleTransform scale = new(0.96, 0.96);
        card.RenderTransform = scale;
        card.Opacity = 0;
        dialog.Loaded += (_, _) =>
        {
            Duration duration = TimeSpan.FromMilliseconds(180);
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
        };

        dialog.ShowDialog();
        return result;
    }
}
