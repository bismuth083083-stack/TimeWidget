using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TimeWidget.Models;
using TimeWidget.Services;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TimeWidget;

public partial class MediaWidgetWindow : Window
{
    private readonly DispatcherTimer _mediaRefreshTimer;
    private readonly DispatcherTimer _progressRenderTimer;
    private readonly DispatcherTimer _spectrumAnalysisTimer;
    private readonly DispatcherTimer _spectrumRenderTimer;
    private readonly AudioSpectrumService _audioSpectrumService = new();
    private readonly FftSpectrumAnalyzer _spectrumAnalyzer = new();
    private readonly SpectrumSmoother _spectrumSmoother = new();
    private readonly MediaProgressTracker _progressTracker = new();
    private readonly CoverArtService _coverArtService = new();
    private readonly SemaphoreSlim _mediaRefreshGate = new(1, 1);
    private readonly SemaphoreSlim _seekGate = new(1, 1);

    /// <summary>Media keys with a cover fetch in flight, so a key is never resolved twice.</summary>
    private readonly HashSet<string> _coverFetchInFlight = new(StringComparer.Ordinal);
    private readonly float[] _fftSamples = new float[FftSpectrumAnalyzer.FftSize];
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private WidgetSettings _settings = new();
    private bool _isClosed;
    private bool _isLoaded;
    private DateTime _lastSpectrumSampleTime = DateTime.MinValue;
    private DateTime _lastSpectrumRestartTime = DateTime.MinValue;
    private string? _lastMediaKey;
    private string? _loadedThumbnailMediaKey;
    private int _sessionGeneration;
    private bool _currentSessionCanSeek;
    private bool _isPlayingNow;
    private bool _isSeekDragging;
    private bool _isSeekCommitPending;
    private DateTime _lastSeekRequestTime = DateTime.MinValue;

    public MediaWidgetWindow()
    {
        InitializeComponent();

        _mediaRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _mediaRefreshTimer.Tick += async (_, _) => await RefreshRecognitionAsync(forceReset: false);

        _progressRenderTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _progressRenderTimer.Tick += (_, _) => RenderProgress(_progressTracker.GetSnapshot());

        _spectrumAnalysisTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _spectrumAnalysisTimer.Tick += (_, _) =>
        {
            AnalyzeSpectrum();
        };

        _spectrumRenderTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _spectrumRenderTimer.Tick += (_, _) =>
        {
            UpdateSpectrum();
        };

        _audioSpectrumService.CaptureUnavailable += AudioSpectrumService_CaptureUnavailable;
        _audioSpectrumService.CaptureAvailable += AudioSpectrumService_CaptureAvailable;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.Load();
        SpectrumControl.HeightMultiplier = _settings.MediaSpectrumHeightMultiplier;
        _settings.MediaSpectrumHeightMultiplier = SpectrumControl.HeightMultiplier;
        SpectrumHeightSlider.Value = SpectrumControl.HeightMultiplier;
        SeekMenuItem.IsChecked = _settings.MediaSeekEnabled;
        Topmost = _settings.MediaTopmost;
        TopmostMenuItem.IsChecked = _settings.MediaTopmost;
        LockMenuItem.IsChecked = _settings.MediaIsLocked;
        ResizeMenuItem.IsChecked = _settings.MediaIsResizable;
        ApplyResizeMode();
        if (_settings.MediaWidth.HasValue && _settings.MediaHeight.HasValue)
        {
            Width = _settings.MediaWidth.Value;
            Height = _settings.MediaHeight.Value;
        }
        RestorePosition();
        UpdateSeekInteractionState();

        _audioSpectrumService.Start();
        _spectrumAnalysisTimer.Start();
        _spectrumRenderTimer.Start();

        await InitializeMediaSessionAsync();
        _mediaRefreshTimer.Start();
        _progressRenderTimer.Start();
        _isLoaded = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _isClosed = true;
        _mediaRefreshTimer.Stop();
        _progressRenderTimer.Stop();
        _spectrumAnalysisTimer.Stop();
        _spectrumRenderTimer.Stop();
        SaveSettings();
        UnsubscribeSessionManager();
        UnsubscribeCurrentSession();
        _audioSpectrumService.CaptureUnavailable -= AudioSpectrumService_CaptureUnavailable;
        _audioSpectrumService.CaptureAvailable -= AudioSpectrumService_CaptureAvailable;
        _audioSpectrumService.Dispose();
        _coverArtService.Dispose();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.MediaIsLocked)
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
        _settings.MediaTopmost = TopmostMenuItem.IsChecked;
        Topmost = _settings.MediaTopmost;
        SaveSettings();
    }

    private void LockMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.MediaIsLocked = LockMenuItem.IsChecked;
        SaveSettings();
    }

    private void ResizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.MediaIsResizable = ResizeMenuItem.IsChecked;
        ApplyResizeMode();
        SaveSettings();
    }

    private void SeekMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _settings.MediaSeekEnabled = SeekMenuItem.IsChecked;
        if (!_settings.MediaSeekEnabled)
        {
            CancelSeekInteraction();
        }

        UpdateSeekInteractionState();
        SaveSettings();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isLoaded || !_settings.MediaIsResizable)
        {
            return;
        }

        WindowSnapService.SnapResize(this);
        SaveSettings();
    }

    private void MediaContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Rect roundedBounds = new(0, 0, MediaContentGrid.ActualWidth, MediaContentGrid.ActualHeight);
        RectangleGeometry roundedClip = new(roundedBounds, 16, 16);
        MediaContentGrid.Clip = roundedClip;
        AlbumDimOverlay.Clip = roundedClip.Clone();
    }

    private async Task InitializeMediaSessionAsync()
    {
        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _sessionManager.SessionsChanged += SessionManager_SessionsChanged;
            _sessionManager.CurrentSessionChanged += SessionManager_CurrentSessionChanged;
            UpdateCurrentSession(_sessionManager.GetCurrentSession());
            await RefreshMediaInfoAsync();
        }
        catch
        {
            ShowNoMedia();
        }
    }

    private async void SessionManager_SessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                UpdateCurrentSession(sender.GetCurrentSession());
                _ = RefreshMediaInfoAsync();
            }
        });
    }

    private async void SessionManager_CurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                UpdateCurrentSession(sender.GetCurrentSession());
                _ = RefreshMediaInfoAsync();
            }
        });
    }

    private async void CurrentSession_MediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed && ReferenceEquals(sender, _currentSession))
            {
                // Some players publish the text metadata before the thumbnail is ready.
                // Let the next refresh retry the cover even when the title did not change.
                _loadedThumbnailMediaKey = null;
                _ = RefreshMediaInfoAsync();
            }
        });
    }

    private async void CurrentSession_PlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender,
        PlaybackInfoChangedEventArgs args)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                RefreshPlaybackAndTimeline(sender);
            }
        });
    }

    private async void CurrentSession_TimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                RefreshPlaybackAndTimeline(sender);
            }
        });
    }

    private void UpdateCurrentSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(_currentSession, session))
        {
            return;
        }

        CancelSeekInteraction();
        UnsubscribeCurrentSession();
        _currentSession = session;
        _sessionGeneration++;
        _lastMediaKey = null;
        _loadedThumbnailMediaKey = null;
        _progressTracker.Reset();

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += CurrentSession_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += CurrentSession_PlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged += CurrentSession_TimelinePropertiesChanged;
        }

        UpdateSeekInteractionState();
    }

    private async Task RefreshMediaInfoAsync()
    {
        if (_isClosed)
        {
            return;
        }

        if (!await _mediaRefreshGate.WaitAsync(0))
        {
            return;
        }

        GlobalSystemMediaTransportControlsSession? session = _currentSession;
        int generation = _sessionGeneration;

        try
        {
            if (session is null)
            {
                ShowNoMedia();
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties properties =
                await session.TryGetMediaPropertiesAsync();
            if (_isClosed || generation != _sessionGeneration)
            {
                return;
            }

            GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo =
                session.GetPlaybackInfo();
            GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties =
                session.GetTimelineProperties();

            string title = string.IsNullOrWhiteSpace(properties.Title) ? "Unknown title" : properties.Title;
            string artist = string.IsNullOrWhiteSpace(properties.Artist) ? "Unknown artist" : properties.Artist;
            string source = string.IsNullOrWhiteSpace(session.SourceAppUserModelId)
                ? "Unknown source"
                : session.SourceAppUserModelId;
            string mediaKey = $"{source}\n{title}\n{artist}\n{properties.AlbumTitle}";

            _progressTracker.SetMedia(mediaKey);
            TitleText.Text = title;
            ArtistText.Text = artist;
            AutomationProperties.SetName(TitleText, $"标题：{title}");
            AutomationProperties.SetName(ArtistText, $"作者：{artist}");
            SourceText.Text = source;
            UpdatePlaybackUi(playbackInfo);
            SynchronizeTimeline(timelineProperties, playbackInfo);

            bool mediaChanged = !string.Equals(_lastMediaKey, mediaKey, StringComparison.Ordinal);
            if (mediaChanged)
            {
                _lastMediaKey = mediaKey;
                _loadedThumbnailMediaKey = null;
                ClearThumbnail();
            }

            if (!string.Equals(_loadedThumbnailMediaKey, mediaKey, StringComparison.Ordinal))
            {
                // Cover resolution can hit the network (ECHO streaming sources), so it must
                // not run inline on the UI thread. Never resolve the same key twice at once.
                if (!_coverFetchInFlight.Contains(mediaKey))
                {
                    _coverFetchInFlight.Add(mediaKey);
                    _ = ApplyCoverArtAsync(properties.Thumbnail, mediaKey, source, generation);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Media refresh failed: {ex}");
            if (_currentSession is null)
            {
                ShowNoMedia();
            }
        }
        finally
        {
            _mediaRefreshGate.Release();
        }
    }

    /// <summary>
    /// Resolves artwork off the UI thread, then applies it back on the dispatcher.
    /// ECHO's streaming cover path involves local HTTP + a CDN download, so this must never
    /// block the refresh tick.
    /// </summary>
    private async Task ApplyCoverArtAsync(
        IRandomAccessStreamReference? thumbnail,
        string mediaKey,
        string sourceAumid,
        int generation)
    {
        BitmapSource? image;
        try
        {
            image = await Task.Run(() => _coverArtService.TryResolve(thumbnail, mediaKey, sourceAumid));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Album artwork resolution failed: {ex.Message}");
            image = null;
        }
        finally
        {
            _coverFetchInFlight.Remove(mediaKey);
        }

        if (image is null)
        {
            return;
        }

        if (_isClosed
            || generation != _sessionGeneration
            || !string.Equals(_lastMediaKey, mediaKey, StringComparison.Ordinal))
        {
            return;
        }

        ApplyCoverArtImage(image, mediaKey);
    }

    private void ApplyCoverArtImage(BitmapSource image, string mediaKey)
    {
        try
        {
            AlbumArtShape.Fill = new ImageBrush(image)
            {
                Stretch = Stretch.UniformToFill
            };
            AlbumArtImage.Source = image;
            AlbumBlurBackground.Fill = new ImageBrush(image)
            {
                Stretch = Stretch.UniformToFill
            };
            AlbumBlurBackground.Visibility = Visibility.Visible;
            AlbumDimOverlay.Visibility = Visibility.Visible;
            TitleText.TextBrush = GetThemeBrush("TextPrimaryBrush");
            ArtistText.TextBrush = GetThemeBrush("TextSecondaryBrush");
            PlaybackStatusText.Foreground = GetThemeBrush("TextSecondaryBrush");

            Color albumAccent = ExtractAlbumAccentColor(image);
            SolidColorBrush accentBrush = new(albumAccent);
            accentBrush.Freeze();

            double luminance = (0.299 * albumAccent.R + 0.587 * albumAccent.G + 0.114 * albumAccent.B) / 255.0;
            SolidColorBrush onAccentBrush = new(luminance > 0.68
                ? Color.FromRgb(0x10, 0x12, 0x18)
                : Colors.White);
            onAccentBrush.Freeze();

            PlayPauseButton.Background = accentBrush;
            PlayPauseButton.Foreground = onAccentBrush;
            MediaProgressBar.Foreground = accentBrush;
            SpectrumControl.ClearValue(Controls.SpectrumBarsControl.BarBrushProperty);
            SpectrumControl.AccentColor = albumAccent;

            AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(AlbumArtImage, $"专辑封面：{TitleText.Text}");
            _loadedThumbnailMediaKey = mediaKey;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Album artwork apply failed: {ex.Message}");
        }
    }

    private void ClearThumbnail()
    {
        _loadedThumbnailMediaKey = null;
        _coverFetchInFlight.Clear();
        _coverArtService.Reset();
        AlbumArtShape.Fill = GetThemeBrush("ChipBrush");
        AlbumArtImage.Source = null;
        AlbumBlurBackground.Fill = null;
        AlbumBlurBackground.Visibility = Visibility.Collapsed;
        AlbumDimOverlay.Visibility = Visibility.Collapsed;
        TitleText.TextBrush = GetThemeBrush("TextPrimaryBrush");
        ArtistText.TextBrush = GetThemeBrush("TextSecondaryBrush");
        PlaybackStatusText.Foreground = GetThemeBrush("TextMutedBrush");
        PlayPauseButton.SetResourceReference(BackgroundProperty, "AccentBrush");
        PlayPauseButton.SetResourceReference(ForegroundProperty, "OnAccentText");
        MediaProgressBar.SetResourceReference(ForegroundProperty, "AccentBrush");
        SpectrumControl.ClearValue(Controls.SpectrumBarsControl.BarBrushProperty);
        SpectrumControl.ClearValue(Controls.SpectrumBarsControl.AccentColorProperty);
        AlbumArtPlaceholder.Visibility = Visibility.Visible;
        AutomationProperties.SetName(AlbumArtImage, "专辑封面：未加载");
    }

    private static Color ExtractAlbumAccentColor(BitmapSource source)
    {
        try
        {
            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                return WidgetAppearanceService.CurrentAccentColor;
            }

            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            const int hueBins = 24;
            double[] binWeight = new double[hueBins];
            double[] binR = new double[hueBins];
            double[] binG = new double[hueBins];
            double[] binB = new double[hueBins];

            double fallbackWeight = 0;
            double fallbackR = 0;
            double fallbackG = 0;
            double fallbackB = 0;

            int stepX = Math.Max(1, width / 36);
            int stepY = Math.Max(1, height / 36);

            for (int y = 0; y < height; y += stepY)
            {
                int rowOffset = y * stride;
                for (int x = 0; x < width; x += stepX)
                {
                    int idx = rowOffset + x * 4;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    byte a = pixels[idx + 3];
                    if (a < 128) continue;

                    RgbToHsl(r, g, b, out double h, out double s, out double l);

                    double lumWeight = 1.0 - Math.Abs(l - 0.52) * 1.1;
                    if (lumWeight < 0.08) lumWeight = 0.08;

                    fallbackWeight += lumWeight;
                    fallbackR += r * lumWeight;
                    fallbackG += g * lumWeight;
                    fallbackB += b * lumWeight;

                    if (s >= 0.14 && l >= 0.10 && l <= 0.90)
                    {
                        double w = (0.30 + s * s * 1.80) * lumWeight;
                        int bin = (int)Math.Floor(h / (360.0 / hueBins)) % hueBins;
                        if (bin < 0) bin += hueBins;
                        binWeight[bin] += w;
                        binR[bin] += r * w;
                        binG[bin] += g * w;
                        binB[bin] += b * w;
                    }
                }
            }

            int bestBin = -1;
            double bestScore = 0;
            for (int i = 0; i < hueBins; i++)
            {
                // Combine with immediate neighbors so colors near a bin edge are not split.
                int prev = (i + hueBins - 1) % hueBins;
                int next = (i + 1) % hueBins;
                double score = binWeight[i] + 0.35 * (binWeight[prev] + binWeight[next]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestBin = i;
                }
            }

            byte rawR;
            byte rawG;
            byte rawB;
            if (bestBin >= 0 && binWeight[bestBin] > 0)
            {
                rawR = (byte)Math.Clamp(Math.Round(binR[bestBin] / binWeight[bestBin]), 0, 255);
                rawG = (byte)Math.Clamp(Math.Round(binG[bestBin] / binWeight[bestBin]), 0, 255);
                rawB = (byte)Math.Clamp(Math.Round(binB[bestBin] / binWeight[bestBin]), 0, 255);
            }
            else if (fallbackWeight > 0)
            {
                rawR = (byte)Math.Clamp(Math.Round(fallbackR / fallbackWeight), 0, 255);
                rawG = (byte)Math.Clamp(Math.Round(fallbackG / fallbackWeight), 0, 255);
                rawB = (byte)Math.Clamp(Math.Round(fallbackB / fallbackWeight), 0, 255);
            }
            else
            {
                return WidgetAppearanceService.CurrentAccentColor;
            }

            RgbToHsl(rawR, rawG, rawB, out double finalH, out double finalS, out double finalL);
            if (finalS < 0.12)
            {
                // Monochrome cover: keep a crisp light silver-white accent.
                return Color.FromRgb(0xE6, 0xEC, 0xF5);
            }

            finalS = Math.Clamp(finalS, 0.42, 0.90);
            finalL = Math.Clamp(finalL, 0.48, 0.72);
            return HslToRgb(finalH, finalS, finalL);
        }
        catch
        {
            return WidgetAppearanceService.CurrentAccentColor;
        }
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        l = (max + min) * 0.5;
        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
        if (Math.Abs(max - r) < 1e-6)
        {
            h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
        }
        else if (Math.Abs(max - g) < 1e-6)
        {
            h = ((b - r) / delta) + 2.0;
        }
        else
        {
            h = ((r - g) / delta) + 4.0;
        }

        h *= 60.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c * 0.5;

        double r1;
        double g1;
        double b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }

    private static Brush GetThemeBrush(string key)
    {
        return (Brush)Application.Current.FindResource(key);
    }

    private void RefreshPlaybackAndTimeline(GlobalSystemMediaTransportControlsSession session)
    {
        if (_isClosed || !ReferenceEquals(session, _currentSession))
        {
            return;
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo = session.GetPlaybackInfo();
            UpdatePlaybackUi(playbackInfo);
            SynchronizeTimeline(session.GetTimelineProperties(), playbackInfo);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Media timeline refresh failed: {ex}");
        }
    }

    private void UpdatePlaybackUi(GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo)
    {
        PlaybackStatusText.Text = GetPlaybackStatusText(playbackInfo.PlaybackStatus);
        _isPlayingNow = playbackInfo.PlaybackStatus
            == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        PlayPauseButton.Content = playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            ? "\uE769"
            : "\uE768";
        AutomationProperties.SetName(PlayPauseButton, _isPlayingNow ? "暂停" : "播放");
        _currentSessionCanSeek = playbackInfo.Controls.IsPlaybackPositionEnabled;
        UpdateSeekInteractionState();
    }

    private void SynchronizeTimeline(
        GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo)
    {
        MediaTimelineSample sample = new(
            timelineProperties.StartTime,
            timelineProperties.EndTime,
            timelineProperties.MinSeekTime,
            timelineProperties.MaxSeekTime,
            timelineProperties.Position,
            timelineProperties.LastUpdatedTime);
        bool isPlaying = playbackInfo.PlaybackStatus
            == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double playbackRate = playbackInfo.PlaybackRate ?? 1;

        RenderProgress(_progressTracker.Synchronize(sample, isPlaying, playbackRate));
    }

    private void RenderProgress(MediaProgressSnapshot progress)
    {
        if (_isClosed)
        {
            return;
        }

        if (_isSeekDragging || _isSeekCommitPending)
        {
            return;
        }

        if (progress.Mode == MediaProgressMode.ElapsedOnly)
        {
            // The player exposes no duration at all (e.g. the official NetEase
            // Cloud Music client). Show a live elapsed counter plus a pulsing bar
            // so the widget still communicates progress.
            PositionText.Text = FormatMediaTime(progress.Position);
            DurationText.Text = "--:--";
            MediaProgressBar.Opacity = 1;
            MediaProgressBar.IsIndeterminate = true;
            AutomationProperties.SetHelpText(MediaProgressBar, $"已播放 {PositionText.Text}（播放器未提供总时长）");
            UpdateSeekInteractionState();
            return;
        }

        if (!progress.IsAvailable)
        {
            PositionText.Text = "00:00";
            DurationText.Text = "--:--";
            MediaProgressBar.IsIndeterminate = false;
            MediaProgressBar.Opacity = 1;
            MediaProgressBar.Value = 0;
            AutomationProperties.SetHelpText(MediaProgressBar, "00:00 / --:--");
            UpdateSeekInteractionState();
            return;
        }

        MediaProgressBar.IsIndeterminate = false;
        MediaProgressBar.Opacity = 1;
        PositionText.Text = FormatMediaTime(progress.Position);
        DurationText.Text = FormatMediaTime(progress.Duration);
        MediaProgressBar.Value = Math.Clamp(
            progress.Position.TotalMilliseconds / progress.Duration.TotalMilliseconds,
            0,
            1);
        AutomationProperties.SetHelpText(MediaProgressBar, $"{PositionText.Text} / {DurationText.Text}");
        UpdateSeekInteractionState();
    }

    private void MediaProgressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanSeekCurrentMedia())
        {
            return;
        }

        _isSeekDragging = true;
        MediaProgressBar.CaptureMouse();
        double ratio = GetSeekRatio(e.GetPosition(MediaProgressBar).X);
        RenderSeekPreview(ratio);
        _ = TrySeekAsync(ratio, waitForPrevious: false);
        e.Handled = true;
    }

    private void MediaProgressBar_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSeekDragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        double ratio = GetSeekRatio(e.GetPosition(MediaProgressBar).X);
        RenderSeekPreview(ratio);
        if (DateTime.UtcNow - _lastSeekRequestTime >= TimeSpan.FromMilliseconds(150))
        {
            _lastSeekRequestTime = DateTime.UtcNow;
            _ = TrySeekAsync(ratio, waitForPrevious: false);
        }

        e.Handled = true;
    }

    private async void MediaProgressBar_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSeekDragging)
        {
            return;
        }

        double ratio = GetSeekRatio(e.GetPosition(MediaProgressBar).X);
        RenderSeekPreview(ratio);
        _isSeekDragging = false;
        _isSeekCommitPending = true;
        MediaProgressBar.ReleaseMouseCapture();
        e.Handled = true;

        bool changed = await TrySeekAsync(ratio, waitForPrevious: true);
        _isSeekCommitPending = false;
        if (_isClosed)
        {
            return;
        }

        if (changed && _currentSession is not null)
        {
            await Task.Delay(120);
            RefreshPlaybackAndTimeline(_currentSession);
        }
        else
        {
            RenderProgress(_progressTracker.GetSnapshot());
        }
    }

    private void MediaProgressBar_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isSeekDragging)
        {
            return;
        }

        _isSeekDragging = false;
        RenderProgress(_progressTracker.GetSnapshot());
    }

    private async Task<bool> TrySeekAsync(double ratio, bool waitForPrevious)
    {
        bool entered = waitForPrevious
            ? await _seekGate.WaitAsync(TimeSpan.FromSeconds(1))
            : await _seekGate.WaitAsync(0);
        if (!entered)
        {
            return false;
        }

        try
        {
            GlobalSystemMediaTransportControlsSession? session = _currentSession;
            if (_isClosed || session is null || !CanSeekCurrentMedia())
            {
                return false;
            }

            TimeSpan? target = GetAbsoluteSeekPosition(session, ratio);
            if (!target.HasValue)
            {
                return false;
            }

            return await session.TryChangePlaybackPositionAsync(target.Value.Ticks).AsTask();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Media seek failed: {ex.Message}");
            return false;
        }
        finally
        {
            _seekGate.Release();
        }
    }

    private bool CanSeekCurrentMedia()
    {
        return _settings.MediaSeekEnabled
            && _currentSession is not null
            && _currentSessionCanSeek
            && _progressTracker.GetSnapshot().IsAvailable;
    }

    private static TimeSpan? GetAbsoluteSeekPosition(
        GlobalSystemMediaTransportControlsSession session,
        double ratio)
    {
        GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
        TimeSpan start;
        TimeSpan duration;
        if (timeline.EndTime > timeline.StartTime)
        {
            start = timeline.StartTime;
            duration = timeline.EndTime - timeline.StartTime;
        }
        else if (timeline.MaxSeekTime > timeline.MinSeekTime)
        {
            start = timeline.MinSeekTime;
            duration = timeline.MaxSeekTime - timeline.MinSeekTime;
        }
        else
        {
            return null;
        }

        return start + TimeSpan.FromTicks((long)(duration.Ticks * Math.Clamp(ratio, 0, 1)));
    }

    private double GetSeekRatio(double pointerX)
    {
        return MediaProgressBar.ActualWidth <= 0
            ? 0
            : Math.Clamp(pointerX / MediaProgressBar.ActualWidth, 0, 1);
    }

    private void RenderSeekPreview(double ratio)
    {
        MediaProgressSnapshot progress = _progressTracker.GetSnapshot();
        if (!progress.IsAvailable)
        {
            return;
        }

        TimeSpan position = TimeSpan.FromTicks((long)(progress.Duration.Ticks * Math.Clamp(ratio, 0, 1)));
        PositionText.Text = FormatMediaTime(position);
        DurationText.Text = FormatMediaTime(progress.Duration);
        MediaProgressBar.Value = Math.Clamp(ratio, 0, 1);
    }

    private void UpdateSeekInteractionState()
    {
        bool hasTimeline = _progressTracker.GetSnapshot().IsAvailable;
        bool enabled = _settings.MediaSeekEnabled && _currentSessionCanSeek && hasTimeline;
        MediaProgressBar.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        MediaProgressBar.ToolTip = !_settings.MediaSeekEnabled
            ? "可在右键菜单中开启实验性进度拖动。"
            : !_currentSessionCanSeek
                ? "当前播放器未向 Windows 开放进度拖动接口。"
                : hasTimeline
                    ? "点击或拖动以调整播放进度。"
                    : "当前播放器未提供有效的媒体时长。";
    }

    private void CancelSeekInteraction()
    {
        _isSeekDragging = false;
        _isSeekCommitPending = false;
        if (MediaProgressBar.IsMouseCaptured)
        {
            MediaProgressBar.ReleaseMouseCapture();
        }
    }

    private static string FormatMediaTime(TimeSpan time)
    {
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        await TryControlSessionAsync(session => session.TrySkipPreviousAsync().AsTask());
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        await TryControlSessionAsync(session => session.TryTogglePlayPauseAsync().AsTask());
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        await TryControlSessionAsync(session => session.TrySkipNextAsync().AsTask());
    }

    private async Task TryControlSessionAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        try
        {
            GlobalSystemMediaTransportControlsSession? session = _sessionManager?.GetCurrentSession() ?? _currentSession;
            if (session is not null)
            {
                await action(session);
                await RefreshMediaInfoAsync();
            }
        }
        catch
        {
        }
    }

    private void AnalyzeSpectrum()
    {
        if (_isClosed)
        {
            return;
        }

        try
        {
            bool hasSamples = _audioSpectrumService.TryGetLatestSamples(FftSpectrumAnalyzer.FftSize, _fftSamples);
            double[] spectrum = hasSamples
                ? _spectrumAnalyzer.Analyze(_fftSamples, _audioSpectrumService.SampleRate)
                : Array.Empty<double>();

            // "Has samples" is not the same as "has audible audio": a loopback
            // bound to a device that no longer carries sound keeps delivering
            // zeros forever. Treat a flat spectrum during playback as stale so the
            // capture can be rebound instead of staying dead permanently.
            bool audible = false;
            for (int i = 0; i < spectrum.Length; i++)
            {
                if (spectrum[i] > 0.02)
                {
                    audible = true;
                    break;
                }
            }

            if (audible)
            {
                _lastSpectrumSampleTime = DateTime.UtcNow;
            }
            else
            {
                RestartSpectrumCaptureIfStale();
            }

            _spectrumSmoother.SetTarget(spectrum);
            _audioSpectrumService.AssureDefaultDevice();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Spectrum analysis failed: {ex}");
            _spectrumSmoother.SetTarget(Array.Empty<double>());
        }
    }

    private void UpdateSpectrum()
    {
        if (_isClosed)
        {
            return;
        }

        try
        {
            SpectrumControl.Values = _spectrumSmoother.NextFrame();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Spectrum render update failed: {ex}");
            SpectrumControl.Values = _spectrumSmoother.Decay();
        }
    }

    private void AudioSpectrumService_CaptureUnavailable(object? sender, string message)
    {
        if (_isClosed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed)
            {
                AudioStatusText.Text = message;
                AudioStatusText.Visibility = Visibility.Visible;
            }
        });
    }

    private void ShowNoMedia()
    {
        CancelSeekInteraction();
        _currentSessionCanSeek = false;
        _lastMediaKey = null;
        _loadedThumbnailMediaKey = null;
        _progressTracker.Reset();
        TitleText.Text = "No media playing";
        ArtistText.Text = "Unknown artist";
        AutomationProperties.SetName(TitleText, "标题：No media playing");
        AutomationProperties.SetName(ArtistText, "作者：Unknown artist");
        SourceText.Text = "No source";
        PlaybackStatusText.Text = "Stopped";
        PlayPauseButton.Content = "\uE768";
        AutomationProperties.SetName(PlayPauseButton, "播放");
        PositionText.Text = "00:00";
        DurationText.Text = "--:--";
        MediaProgressBar.IsIndeterminate = false;
        MediaProgressBar.Opacity = 1;
        MediaProgressBar.Value = 0;
        AutomationProperties.SetHelpText(MediaProgressBar, "00:00 / --:--");
        UpdateSeekInteractionState();
        ClearThumbnail();
    }

    private static string GetPlaybackStatusText(GlobalSystemMediaTransportControlsSessionPlaybackStatus status)
    {
        return status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "Playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "Paused",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "Stopped",
            _ => "Stopped"
        };
    }

    private void CloseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SpectrumHeightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // ValueChanged also fires while InitializeComponent is creating the controls.
        if (!_isLoaded || _isClosed) return;
        _settings.MediaSpectrumHeightMultiplier = Math.Round(e.NewValue, 1);
        SpectrumControl.HeightMultiplier = _settings.MediaSpectrumHeightMultiplier;
    }

    private void ResetSpectrumHeightMenuItem_Click(object sender, RoutedEventArgs e)
    {
        SpectrumHeightSlider.Value = 1.0;
    }

    private void SpectrumHeightMenuItem_SubmenuClosed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _isClosed) return;
        try
        {
            SettingsStore.Update(settings => settings.MediaSpectrumHeightMultiplier = _settings.MediaSpectrumHeightMultiplier);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Spectrum height setting save failed: {ex.Message}");
        }
    }

    private async void RefreshRecognitionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await RefreshRecognitionAsync(forceReset: true);
    }

    private async Task RefreshRecognitionAsync(bool forceReset)
    {
        try
        {
            if (_isClosed)
            {
                return;
            }

            if (_sessionManager is null)
            {
                await InitializeMediaSessionAsync();
                return;
            }

            UpdateCurrentSession(_sessionManager.GetCurrentSession());
            if (forceReset)
            {
                _lastMediaKey = null;
                _loadedThumbnailMediaKey = null;
                _progressTracker.Reset();
            }

            await RefreshMediaInfoAsync();
        }
        catch
        {
            ShowNoMedia();
        }
    }

    private void RestorePosition()
    {
        if (_settings.MediaLeft.HasValue && _settings.MediaTop.HasValue)
        {
            Left = _settings.MediaLeft.Value;
            Top = _settings.MediaTop.Value;
            KeepWindowOnScreen();
        }
    }

    private void SaveSettings()
    {
        SettingsStore.Update(settings =>
        {
            settings.MediaLeft = Left;
            settings.MediaTop = Top;
            settings.MediaWidth = Width;
            settings.MediaHeight = Height;
            settings.MediaTopmost = Topmost;
            settings.MediaIsLocked = LockMenuItem.IsChecked;
            settings.MediaIsResizable = ResizeMenuItem.IsChecked;
            settings.MediaSeekEnabled = SeekMenuItem.IsChecked;
            settings.MediaSpectrumHeightMultiplier = _settings.MediaSpectrumHeightMultiplier;
        });
    }

    private void AudioSpectrumService_CaptureAvailable(object? sender, EventArgs e)
    {
        if (_isClosed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed)
            {
                AudioStatusText.Text = string.Empty;
                AudioStatusText.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void RestartSpectrumCaptureIfStale()
    {
        // Only rebind while something is supposed to be audible; silence during a
        // pause is expected and must not trigger capture churn.
        if (!_isPlayingNow)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (_lastSpectrumSampleTime == DateTime.MinValue)
        {
            _lastSpectrumSampleTime = now;
            return;
        }

        if ((now - _lastSpectrumSampleTime).TotalSeconds < 5
            || (now - _lastSpectrumRestartTime).TotalSeconds < 8)
        {
            return;
        }

        _lastSpectrumRestartTime = now;
        _audioSpectrumService.Restart();
    }

    private void KeepWindowOnScreen()
    {
        WindowSnapService.KeepWindowOnScreen(this);
    }

    private void ApplyResizeMode()
    {
        MinWidth = 332;
        MinHeight = 232;
        ResizeMode = _settings.MediaIsResizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
    }

    private void UnsubscribeSessionManager()
    {
        if (_sessionManager is null)
        {
            return;
        }

        _sessionManager.SessionsChanged -= SessionManager_SessionsChanged;
        _sessionManager.CurrentSessionChanged -= SessionManager_CurrentSessionChanged;
        _sessionManager = null;
    }

    private void UnsubscribeCurrentSession()
    {
        if (_currentSession is null)
        {
            return;
        }

        _currentSession.MediaPropertiesChanged -= CurrentSession_MediaPropertiesChanged;
        _currentSession.PlaybackInfoChanged -= CurrentSession_PlaybackInfoChanged;
        _currentSession.TimelinePropertiesChanged -= CurrentSession_TimelinePropertiesChanged;
        _currentSession = null;
    }
}
