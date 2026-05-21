using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using ExifMapper.App.Models;
using ExifMapper.App.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace ExifMapper.App;

public partial class MainWindow : Window
{
    private readonly ExiftoolService _exiftoolService = new();
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private List<GpsTrackPoint> _plottablePoints = new();
    private bool _mapReady;
    private bool _suppressSliderEvent;
    private string? _pendingMapPayload;
    private string? _currentVideoPath;
    private double _selectedOffsetSeconds;
    private double? _pendingPlayerSeekSeconds;
    private string? _playerSourcePath;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        InAppPlayer.MediaOpened += InAppPlayer_MediaOpened;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await MapWebView.EnsureCoreWebView2Async();
            MapWebView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
            MapWebView.NavigationCompleted += MapWebView_NavigationCompleted;

            var mapPath = Path.Combine(AppContext.BaseDirectory, "Web", "map.html");
            if (!File.Exists(mapPath))
            {
                StatusTextBlock.Text = $"Map file not found: {mapPath}";
                return;
            }

            MapWebView.Source = new Uri(mapPath);
            StatusTextBlock.Text = "Map ready. Choose a video and click Load GPS.";
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Failed to initialize map: {ex.Message}";
        }
    }

    private async void LoadButton_Click(object sender, RoutedEventArgs e)
    {
        var videoPath = VideoPathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            StatusTextBlock.Text = "Please choose a video file first.";
            return;
        }

        if (!File.Exists(videoPath))
        {
            StatusTextBlock.Text = "Video file not found.";
            return;
        }

        try
        {
            LoadButton.IsEnabled = false;
            StatusTextBlock.Text = "Running exiftool and parsing GPS data...";

            var exifOutput = await _exiftoolService.ExtractGpsMetadataAsync(videoPath, CancellationToken.None);
            var parsed = GpsParser.Parse(exifOutput);
            _plottablePoints = parsed.Where(p => p.Latitude is not null && p.Longitude is not null).ToList();
            _currentVideoPath = videoPath;

            ConfigureSlider(_plottablePoints);
            await PushPointsToMapAsync(_plottablePoints);

            StatusTextBlock.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Loaded {0} records; mapped {1} points; skipped {2} records without coordinates.",
                parsed.Count,
                _plottablePoints.Count,
                parsed.Count - _plottablePoints.Count);
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Load failed: {ex.Message}";
        }
        finally
        {
            LoadButton.IsEnabled = true;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Video files|*.mp4;*.mov;*.m4v;*.avi;*.mkv|All files|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true)
        {
            VideoPathTextBox.Text = dialog.FileName;
            _currentVideoPath = dialog.FileName;
        }
    }

    private async void OffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvent || !_mapReady || _plottablePoints.Count == 0)
        {
            return;
        }

        await ExecuteMapScriptAsync(
            string.Format(
                CultureInfo.InvariantCulture,
                "window.highlightByOffset({0});",
                e.NewValue));

        _selectedOffsetSeconds = e.NewValue;
        UpdateOffsetLabel(_selectedOffsetSeconds);
    }

    private void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var message = JsonSerializer.Deserialize<MapMessage>(e.WebMessageAsJson, _jsonOptions);
            if (message is null || !string.Equals(message.Type, "pointSelected", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _suppressSliderEvent = true;
            OffsetSlider.Value = Math.Clamp(message.OffsetSeconds, OffsetSlider.Minimum, OffsetSlider.Maximum);
            _suppressSliderEvent = false;
            _selectedOffsetSeconds = OffsetSlider.Value;
            UpdateOffsetLabel(_selectedOffsetSeconds);
        }
        catch
        {
            // Ignore malformed messages from the web layer.
        }
    }

    private async void MapWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            StatusTextBlock.Text = "Map page failed to load.";
            return;
        }

        _mapReady = true;

        if (!string.IsNullOrWhiteSpace(_pendingMapPayload))
        {
            await ExecuteMapScriptAsync($"window.setTrackData({_pendingMapPayload});");
            _pendingMapPayload = null;
        }
    }

    private void ConfigureSlider(List<GpsTrackPoint> points)
    {
        if (points.Count == 0)
        {
            OffsetSlider.IsEnabled = false;
            OffsetSlider.Minimum = 0;
            OffsetSlider.Maximum = 1;
            OffsetSlider.Value = 0;
            _selectedOffsetSeconds = 0;
            UpdateOffsetLabel(_selectedOffsetSeconds);
            PlayInAppButton.IsEnabled = false;
            LaunchVlcButton.IsEnabled = false;
            PauseInAppButton.IsEnabled = false;
            return;
        }

        var maxOffset = points.Max(p => p.OffsetSeconds);
        OffsetSlider.Minimum = 0;
        OffsetSlider.Maximum = Math.Max(1, maxOffset);
        OffsetSlider.Value = 0;
        OffsetSlider.IsEnabled = true;
        _selectedOffsetSeconds = 0;
        UpdateOffsetLabel(_selectedOffsetSeconds);
        PlayInAppButton.IsEnabled = true;
        LaunchVlcButton.IsEnabled = true;
        PauseInAppButton.IsEnabled = true;
    }

    private void PlayInAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureVideoLoaded())
        {
            return;
        }

        try
        {
            _pendingPlayerSeekSeconds = _selectedOffsetSeconds;
            if (!string.Equals(_playerSourcePath, _currentVideoPath, StringComparison.OrdinalIgnoreCase))
            {
                _playerSourcePath = _currentVideoPath;
                InAppPlayer.Source = new Uri(_currentVideoPath!);
            }
            else
            {
                SeekAndPlay(_selectedOffsetSeconds);
            }
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"In-app playback failed: {ex.Message}";
        }
    }

    private void PauseInAppButton_Click(object sender, RoutedEventArgs e)
    {
        InAppPlayer.Pause();
    }

    private void LaunchVlcButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureVideoLoaded())
        {
            return;
        }

        try
        {
            var offsetWholeSeconds = Math.Max(0, (int)Math.Round(_selectedOffsetSeconds, MidpointRounding.AwayFromZero));
            var vlcPath = ResolveVlcPath();
            var args = $"--started-from-file --start-time={offsetWholeSeconds} \"{_currentVideoPath}\"";

            Process.Start(new ProcessStartInfo
            {
                FileName = vlcPath,
                Arguments = args,
                UseShellExecute = true,
            });

            StatusTextBlock.Text = $"Opened VLC at {FormatOffsetAsMmSs(_selectedOffsetSeconds)}.";
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Launching VLC failed: {ex.Message}";
        }
    }

    private void InAppPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (_pendingPlayerSeekSeconds is null)
        {
            return;
        }

        SeekAndPlay(_pendingPlayerSeekSeconds.Value);
        _pendingPlayerSeekSeconds = null;
    }

    private void SeekAndPlay(double offsetSeconds)
    {
        var seek = TimeSpan.FromSeconds(Math.Max(0, offsetSeconds));
        InAppPlayer.Position = seek;
        InAppPlayer.Play();
        StatusTextBlock.Text = $"Playing in app at {FormatOffsetAsMmSs(offsetSeconds)}.";
    }

    private bool EnsureVideoLoaded()
    {
        if (string.IsNullOrWhiteSpace(_currentVideoPath))
        {
            StatusTextBlock.Text = "Choose and load a video first.";
            return false;
        }

        if (!File.Exists(_currentVideoPath))
        {
            StatusTextBlock.Text = "Video file not found for playback.";
            return false;
        }

        return true;
    }

    private static string ResolveVlcPath()
    {
        var commonPaths = new[]
        {
            @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe",
        };

        foreach (var path in commonPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return "vlc";
    }

    private void UpdateOffsetLabel(double offsetSeconds)
    {
        var formatted = FormatOffsetAsMmSs(offsetSeconds);
        OffsetLabelTextBlock.Text = string.Format(
            CultureInfo.InvariantCulture,
            "Offset: {0} ({1:0.0}s)",
            formatted,
            offsetSeconds);
    }

    private static string FormatOffsetAsMmSs(double offsetSeconds)
    {
        var safeSeconds = Math.Max(0, offsetSeconds);
        var wholeSeconds = (int)Math.Floor(safeSeconds);
        var minutes = wholeSeconds / 60;
        var seconds = wholeSeconds % 60;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
    }

    private async Task PushPointsToMapAsync(List<GpsTrackPoint> points)
    {
        var payload = points.Select(p => new
        {
            p.Index,
            p.OffsetSeconds,
            TimestampUtc = p.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            p.Latitude,
            p.Longitude,
            p.Speed,
        });

        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        if (!_mapReady)
        {
            _pendingMapPayload = json;
            return;
        }

        await ExecuteMapScriptAsync($"window.setTrackData({json});");
    }

    private async Task ExecuteMapScriptAsync(string script)
    {
        if (MapWebView.CoreWebView2 is null)
        {
            return;
        }

        await MapWebView.ExecuteScriptAsync(script);
    }

    private sealed class MapMessage
    {
        public string Type { get; set; } = string.Empty;

        public double OffsetSeconds { get; set; }

        public int Index { get; set; }
    }
}