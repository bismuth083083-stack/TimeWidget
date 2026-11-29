using System.Windows;
using System.Windows.Input;
using TimeWidget.Models;
using TimeWidget.Services;

namespace TimeWidget;

public partial class GoogleCalendarConfigDialog : Window
{
    private GoogleCalendarSettings _settings;
    private CancellationTokenSource? _authCts;

    public GoogleCalendarConfigDialog()
    {
        InitializeComponent();
        _settings = GoogleCalendarService.LoadSettings();
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        bool isOAuth = string.Equals(_settings.Mode, "OAuth", StringComparison.OrdinalIgnoreCase);
        OAuthModeRadio.IsChecked = isOAuth;
        IcsModeRadio.IsChecked = !isOAuth;

        IcsUrlTextBox.Text = _settings.IcsUrl;
        ClientIdTextBox.Text = _settings.OAuthClientId;
        ClientSecretTextBox.Text = _settings.OAuthClientSecret;
        CalendarIdTextBox.Text = string.IsNullOrWhiteSpace(_settings.CalendarId) ? "primary" : _settings.CalendarId;

        UpdateAccountStatus();
        UpdateModePanels();
    }

    private void UpdateAccountStatus()
    {
        bool signedIn = !string.IsNullOrWhiteSpace(_settings.RefreshToken) || !string.IsNullOrWhiteSpace(_settings.AccessToken);
        AccountStatusText.Text = signedIn
            ? (string.IsNullOrWhiteSpace(_settings.AccountEmail) ? "已授权登录 Google 日历" : $"已登录：{_settings.AccountEmail}")
            : "未登录 Google 账号";
        SignOutButton.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateModePanels()
    {
        if (IcsPanel is null || OAuthPanel is null) return;
        bool isOAuth = OAuthModeRadio.IsChecked == true;
        IcsPanel.Visibility = isOAuth ? Visibility.Collapsed : Visibility.Visible;
        OAuthPanel.Visibility = isOAuth ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e) => UpdateModePanels();

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private async void SignInButton_Click(object sender, RoutedEventArgs e)
    {
        _authCts?.Cancel();
        _authCts = new CancellationTokenSource();
        SignInButton.IsEnabled = false;
        ShowStatus("正在打开浏览器进行 Google 授权，请完成后返回…");

        var result = await GoogleCalendarService.SignInAsync(
            ClientIdTextBox.Text,
            ClientSecretTextBox.Text,
            CalendarIdTextBox.Text,
            _authCts.Token);

        SignInButton.IsEnabled = true;
        _settings = result.Settings;
        UpdateAccountStatus();
        ShowStatus(result.Message);
    }

    private void SignOutButton_Click(object sender, RoutedEventArgs e)
    {
        GoogleCalendarService.SignOut();
        _settings = GoogleCalendarService.LoadSettings();
        UpdateAccountStatus();
        ShowStatus("已退出 Google 账号登录。");
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        bool isOAuth = OAuthModeRadio.IsChecked == true;
        _settings.Mode = isOAuth ? "OAuth" : "Ics";
        _settings.IcsUrl = IcsUrlTextBox.Text.Trim();
        _settings.OAuthClientId = ClientIdTextBox.Text.Trim();
        _settings.OAuthClientSecret = ClientSecretTextBox.Text.Trim();
        _settings.CalendarId = string.IsNullOrWhiteSpace(CalendarIdTextBox.Text) ? "primary" : CalendarIdTextBox.Text.Trim();

        if (!isOAuth && string.IsNullOrWhiteSpace(_settings.IcsUrl))
        {
            ShowStatus("请填写有效的 Google 日历 .ics 链接。");
            return;
        }

        if (isOAuth && string.IsNullOrWhiteSpace(_settings.RefreshToken) && string.IsNullOrWhiteSpace(_settings.AccessToken))
        {
            ShowStatus("请先点击「浏览器登录」完成 Google 账号授权。");
            return;
        }

        GoogleCalendarService.SaveSettings(_settings);
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _authCts?.Cancel();
        DialogResult = false;
        Close();
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
