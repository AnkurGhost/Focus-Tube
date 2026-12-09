using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gtk;
using QuietTube.Core;
using QuietTube.Playback;

namespace QuietTube.UI;

public sealed class MainWindow : Gtk.Window
{
    private readonly MpvPlayer _player = new();

    private readonly Entry _urlEntry;
    private readonly Label _titleLabel;
    private readonly Label _statusLabel;
    private readonly Label _currentTimeLabel;
    private readonly Label _durationLabel;
    private readonly Scale _seekBar;
    private readonly Button _pauseButton;
    private readonly ComboBoxText _qualityBox;
    private readonly ComboBoxText _speedBox;
    private readonly Scale _volumeScale;
    private readonly Label _volumeValueLabel;
    private readonly Button _muteButton;
    private readonly Button _fullscreenButton;
    private readonly EventBox _videoHost;

    private readonly List<VideoTrack> _videoTracks = new();
    private bool _isFullscreen;
    private bool _isPaused = true;
    private bool _isLoaded;
    private bool _isUpdatingSeekBar;
    private bool _isDraggingSeekBar;
    private bool _isRebuildingQualityBox;
    private bool _isUpdatingSpeedBox;
    private bool _isUpdatingVolume;
    private bool _isMuted;
    private double _durationSeconds;
    private string _trackSignature = string.Empty;
    private string _selectedQuality = "Auto";

    private static readonly (double Value, string Label)[] PlaybackSpeeds =
    {
        (0.25, "0.25×"),
        (0.50, "0.5×"),
        (0.75, "0.75×"),
        (1.00, "1×"),
        (1.25, "1.25×"),
        (1.50, "1.5×"),
        (1.75, "1.75×"),
        (2.00, "2×"),
        (2.50, "2.5×"),
        (3.00, "3×")
    };

    public MainWindow() : base("QuietTube")
    {
        SetDefaultSize(1120, 720);
        SetPosition(WindowPosition.Center);
        BorderWidth = 0;
        Resizable = true;

        ApplyTheme();

        var root = new Box(Orientation.Vertical, 14)
        {
            BorderWidth = 20,
            Hexpand = true,
            Vexpand = true
        };
        Add(root);

        var header = new Box(Orientation.Horizontal, 10);
        var brand = new Label("QuietTube")
        {
            Xalign = 0,
            Name = "BrandLabel"
        };
        header.PackStart(brand, false, false, 0);
        root.PackStart(header, false, false, 0);

        var urlRow = new Box(Orientation.Horizontal, 10);
        _urlEntry = new Entry
        {
            PlaceholderText = "Paste a YouTube video or Shorts URL…",
            Hexpand = true,
            Name = "UrlEntry"
        };
        _urlEntry.Activated += (_, _) => PlayCurrentUrl();

        var playButton = new Button("Play")
        {
            Name = "PlayButton"
        };
        playButton.Clicked += (_, _) => PlayCurrentUrl();
        urlRow.PackStart(_urlEntry, true, true, 0);
        urlRow.PackStart(playButton, false, false, 0);
        root.PackStart(urlRow, false, false, 0);

        _titleLabel = new Label("Paste a YouTube link to begin")
        {
            Xalign = 0,
            Ellipsize = Pango.EllipsizeMode.End,
            MaxWidthChars = 100,
            Name = "VideoTitle"
        };
        root.PackStart(_titleLabel, false, false, 0);

        _videoHost = new EventBox
        {
            VisibleWindow = true,
            Hexpand = true,
            Vexpand = true,
            CanFocus = true,
            Name = "VideoHost"
        };
        // EventBox provides its own native X11 window. mpv attaches a child
        // window to this surface and fills it as the widget is resized.
        _videoHost.SetSizeRequest(640, 360);
        root.PackStart(_videoHost, true, true, 0);

        var playbackRow = new Box(Orientation.Horizontal, 10)
        {
            Name = "PlaybackControls"
        };
        _pauseButton = new Button("Pause")
        {
            Sensitive = false
        };
        _pauseButton.Clicked += async (_, _) => await TogglePauseAsync();
        _currentTimeLabel = new Label("0:00")
        {
            WidthChars = 6,
            Xalign = 0
        };
        _seekBar = new Scale(Orientation.Horizontal, 0, 1, 0.25)
        {
            DrawValue = false,
            Hexpand = true,
            Sensitive = false,
            CanFocus = true
        };
        _seekBar.AddEvents((int)(Gdk.EventMask.ButtonPressMask | Gdk.EventMask.ButtonReleaseMask));
        _seekBar.ButtonPressEvent += (_, _) => _isDraggingSeekBar = true;
        _seekBar.ButtonReleaseEvent += async (_, _) =>
        {
            _isDraggingSeekBar = false;
            if (_isLoaded)
                await SeekToAsync(_seekBar.Value);
        };
        _seekBar.ValueChanged += async (_, _) =>
        {
            if (!_isUpdatingSeekBar && !_isDraggingSeekBar && _isLoaded)
                await SeekToAsync(_seekBar.Value);
        };
        _durationLabel = new Label("0:00")
        {
            WidthChars = 6,
            Xalign = 1
        };

        _qualityBox = new ComboBoxText
        {
            Sensitive = false,
            Name = "QualityBox"
        };
        _qualityBox.AppendText("Auto");
        _qualityBox.Active = 0;
        _qualityBox.Changed += async (_, _) => await OnQualityChangedAsync();

        var speedLabel = new Label("Speed")
        {
            Xalign = 1
        };
        _speedBox = new ComboBoxText
        {
            Sensitive = false,
            Name = "SpeedBox"
        };
        foreach (var speed in PlaybackSpeeds)
            _speedBox.AppendText(speed.Label);
        _speedBox.Active = Array.FindIndex(PlaybackSpeeds, item => Math.Abs(item.Value - 1.0) < 0.001);
        _speedBox.Changed += async (_, _) => await OnSpeedChangedAsync();

        _fullscreenButton = new Button("Fullscreen");
        _fullscreenButton.Clicked += (_, _) => ToggleFullscreen();

        playbackRow.PackStart(_pauseButton, false, false, 0);
        playbackRow.PackStart(_currentTimeLabel, false, false, 0);
        playbackRow.PackStart(_seekBar, true, true, 0);
        playbackRow.PackStart(_durationLabel, false, false, 0);
        playbackRow.PackStart(_qualityBox, false, false, 0);
        playbackRow.PackStart(speedLabel, false, false, 0);
        playbackRow.PackStart(_speedBox, false, false, 0);
        playbackRow.PackStart(_fullscreenButton, false, false, 0);
        root.PackStart(playbackRow, false, false, 0);

        // Keep volume on its own row so the seek bar and quality/speed controls
        // remain usable in a moderately sized window.
        var volumeRow = new Box(Orientation.Horizontal, 10)
        {
            Name = "VolumeControls"
        };
        var volumeLabel = new Label("Volume")
        {
            Xalign = 0
        };
        _volumeScale = new Scale(Orientation.Horizontal, 0, 100, 1)
        {
            DrawValue = false,
            Value = 100,
            Sensitive = false,
            Hexpand = true,
            WidthRequest = 180,
            CanFocus = true,
            Name = "VolumeScale",
            TooltipText = "Set volume from 0% to 100%"
        };
        _volumeScale.ValueChanged += async (_, _) => await OnVolumeChangedAsync();

        _volumeValueLabel = new Label("100%")
        {
            WidthChars = 5,
            Xalign = 1
        };
        _muteButton = new Button("Mute")
        {
            Sensitive = false,
            Name = "MuteButton"
        };
        _muteButton.Clicked += async (_, _) => await ToggleMuteAsync();

        volumeRow.PackStart(volumeLabel, false, false, 0);
        volumeRow.PackStart(_volumeScale, true, true, 0);
        volumeRow.PackStart(_volumeValueLabel, false, false, 0);
        volumeRow.PackStart(_muteButton, false, false, 0);
        root.PackStart(volumeRow, false, false, 0);

        _statusLabel = new Label("Ready. No feed, homepage, or recommendations.")
        {
            Xalign = 0,
            LineWrap = true,
            Name = "StatusLabel"
        };
        root.PackStart(_statusLabel, false, false, 0);

        _videoHost.Realized += async (_, _) => await StartEmbeddedPlayerAsync();
        KeyPressEvent += OnKeyPress;
        DeleteEvent += (_, _) =>
        {
            _player.Dispose();
            Application.Quit();
        };

        _player.PropertyChanged += OnPlayerPropertyChanged;
        _player.ErrorReported += OnPlayerErrorReported;
        _player.FileLoaded += OnPlayerFileLoaded;

        _urlEntry.GrabFocus();
    }

    private async Task StartEmbeddedPlayerAsync()
    {
        try
        {
            var windowId = X11Native.GetWindowId(_videoHost.Handle);
            if (windowId == 0)
                throw new InvalidOperationException("Could not obtain the X11 window ID for the video area.");

            await _player.StartAsync(windowId);
            _speedBox.Sensitive = true;
            _volumeScale.Sensitive = true;
            _muteButton.Sensitive = true;
            SetStatus("Ready. Paste a YouTube URL and press Play.");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
        }
    }

    private async void PlayCurrentUrl()
    {
        if (!YouTubeUrl.TryNormalize(_urlEntry.Text, out var normalizedUrl, out var validationError))
        {
            SetStatus(validationError);
            return;
        }

        if (!_player.IsReady)
        {
            SetStatus("The embedded player is not ready. Check mpv, GTK3, and XWayland, then restart QuietTube.");
            return;
        }

        try
        {
            ResetPlaybackUi();
            SetStatus("Loading video…");
            await _player.LoadAsync(normalizedUrl);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not start playback: {ex.Message}");
        }
    }

    private void ResetPlaybackUi()
    {
        _isLoaded = false;
        _isPaused = false;
        _durationSeconds = 0;
        _videoTracks.Clear();
        _trackSignature = string.Empty;
        _selectedQuality = "Auto";

        _titleLabel.Text = "Loading video…";
        _pauseButton.Label = "Pause";
        _pauseButton.Sensitive = false;
        _seekBar.Sensitive = false;
        _qualityBox.Sensitive = false;
        _currentTimeLabel.Text = "0:00";
        _durationLabel.Text = "0:00";

        _isUpdatingSeekBar = true;
        _seekBar.SetRange(0, 1);
        _seekBar.Value = 0;
        _isUpdatingSeekBar = false;

        RebuildQualityBox("Auto");
    }

    private async Task TogglePauseAsync()
    {
        if (!_isLoaded)
            return;

        try
        {
            await _player.TogglePauseAsync(_isPaused);
        }
        catch (Exception ex)
        {
            SetStatus($"Playback control failed: {ex.Message}");
        }
    }

    private async Task SeekToAsync(double seconds)
    {
        try
        {
            await _player.SeekAsync(seconds);
        }
        catch (Exception ex)
        {
            SetStatus($"Seeking failed: {ex.Message}");
        }
    }

    private async Task OnSpeedChangedAsync()
    {
        if (_isUpdatingSpeedBox)
            return;

        var selected = _speedBox.ActiveText;
        if (string.IsNullOrWhiteSpace(selected))
            return;

        var numericValue = selected.Replace("×", string.Empty, StringComparison.Ordinal).Trim();
        if (!double.TryParse(numericValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
            return;

        try
        {
            await _player.SetSpeedAsync(speed);
            var label = PlaybackSpeeds.First(item => Math.Abs(item.Value - speed) < 0.001).Label;
            SetStatus(_isLoaded
                ? $"Playback speed: {label}"
                : $"Playback speed set to {label}. It will apply when a video plays.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change playback speed: {ex.Message}");
        }
    }

    private async Task OnVolumeChangedAsync()
    {
        if (_isUpdatingVolume || !_player.IsReady)
            return;

        var volume = Math.Clamp(_volumeScale.Value, 0, 100);
        _volumeValueLabel.Text = $"{Math.Round(volume):0}%";

        try
        {
            await _player.SetVolumeAsync(volume);
            // Moving the slider to an audible level exits mute, matching the
            // behavior users expect from desktop media players.
            if (_isMuted && volume > 0)
                await _player.SetMuteAsync(false);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change volume: {ex.Message}");
        }
    }

    private async Task ToggleMuteAsync()
    {
        if (!_player.IsReady)
            return;

        try
        {
            await _player.SetMuteAsync(!_isMuted);
            SetStatus(_isMuted ? "Audio unmuted." : "Audio muted.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change mute state: {ex.Message}");
        }
    }

    private async Task OnQualityChangedAsync()
    {
        if (_isRebuildingQualityBox || !_isLoaded)
            return;

        var selected = _qualityBox.ActiveText ?? "Auto";
        _selectedQuality = selected;

        try
        {
            if (selected == "Auto")
            {
                await _player.SelectAutoQualityAsync();
                SetStatus("Video quality: Auto");
                return;
            }

            var heightMatch = Regex.Match(selected, "^(\\d+)p$");
            if (!heightMatch.Success || !int.TryParse(heightMatch.Groups[1].Value, out var height))
                return;

            var track = _videoTracks.FirstOrDefault(item => item.Height == height);
            if (track is null)
            {
                SetStatus($"{selected} is not available for this video.");
                return;
            }

            // This changes mpv's active video track. It does not call loadfile,
            // so the current playback timestamp is retained.
            await _player.SelectVideoTrackAsync(track.Id);
            SetStatus($"Video quality: {selected}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change quality: {ex.Message}");
        }
    }

    private void OnPlayerPropertyChanged(string name, JsonElement value)
    {
        GLib.Idle.Add(() =>
        {
            switch (name)
            {
                case "time-pos":
                    if (TryReadDouble(value, out var currentTime))
                    {
                        _currentTimeLabel.Text = FormatTime(currentTime);
                        if (!_isDraggingSeekBar && _durationSeconds > 0)
                        {
                            _isUpdatingSeekBar = true;
                            _seekBar.Value = Math.Clamp(currentTime, 0, _durationSeconds);
                            _isUpdatingSeekBar = false;
                        }
                    }
                    break;

                case "duration":
                    if (TryReadDouble(value, out var duration) && duration > 0)
                    {
                        _durationSeconds = duration;
                        _durationLabel.Text = FormatTime(duration);
                        _isUpdatingSeekBar = true;
                        _seekBar.SetRange(0, duration);
                        _isUpdatingSeekBar = false;
                    }
                    break;

                case "pause":
                    if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _isPaused = value.GetBoolean();
                        _pauseButton.Label = _isPaused ? "Play" : "Pause";
                    }
                    break;

                case "media-title":
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        var title = value.GetString();
                        if (!string.IsNullOrWhiteSpace(title))
                            _titleLabel.Text = title;
                    }
                    break;

                case "track-list":
                    UpdateVideoTracks(value);
                    break;

                case "speed":
                    if (TryReadDouble(value, out var speed))
                        UpdateSpeedSelection(speed);
                    break;

                case "volume":
                    if (TryReadDouble(value, out var volume))
                        UpdateVolumeSelection(volume);
                    break;

                case "mute":
                    if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        UpdateMuteSelection(value.GetBoolean());
                    break;
            }

            return false;
        });
    }

    private void UpdateVolumeSelection(double volume)
    {
        var safeVolume = Math.Clamp(volume, 0, 100);
        _isUpdatingVolume = true;
        _volumeScale.Value = safeVolume;
        _volumeValueLabel.Text = $"{Math.Round(safeVolume):0}%";
        _isUpdatingVolume = false;
    }

    private void UpdateMuteSelection(bool muted)
    {
        _isMuted = muted;
        _muteButton.Label = muted ? "Unmute" : "Mute";
    }

    private void UpdateSpeedSelection(double speed)
    {
        var index = Array.FindIndex(PlaybackSpeeds,
            item => Math.Abs(item.Value - speed) < 0.001);
        if (index < 0)
            return;

        _isUpdatingSpeedBox = true;
        _speedBox.Active = index;
        _isUpdatingSpeedBox = false;
    }

    private void OnPlayerFileLoaded()
    {
        GLib.Idle.Add(() =>
        {
            _isLoaded = true;
            _pauseButton.Sensitive = true;
            _seekBar.Sensitive = true;
            _qualityBox.Sensitive = true;
            _videoHost.GrabFocus();
            SetStatus("Playing. Use Space, arrow keys, or the playback controls.");
            return false;
        });
    }

    private void OnPlayerErrorReported(string message)
    {
        GLib.Idle.Add(() =>
        {
            // Avoid dumping verbose mpv internals into the small status line.
            var display = message.Contains("[error]", StringComparison.OrdinalIgnoreCase) ||
                          message.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)
                ? "YouTube playback failed. Check your connection and update yt-dlp if needed."
                : message;
            SetStatus(display);
            return false;
        });
    }

    private void UpdateVideoTracks(JsonElement tracksJson)
    {
        if (tracksJson.ValueKind != JsonValueKind.Array)
            return;

        var tracks = new List<VideoTrack>();
        foreach (var item in tracksJson.EnumerateArray())
        {
            if (!item.TryGetProperty("type", out var typeElement) || typeElement.GetString() != "video")
                continue;

            var id = ReadInt(item, "id");
            if (id <= 0)
                continue;

            var height = ReadInt(item, "demux-h");
            var width = ReadInt(item, "demux-w");
            var title = ReadString(item, "title");
            var codec = ReadString(item, "codec");

            if (height <= 0)
            {
                var match = Regex.Match(title, "(?<!\\d)(\\d{3,4})p(?!\\d)", RegexOptions.IgnoreCase);
                if (match.Success)
                    int.TryParse(match.Groups[1].Value, out height);
            }

            if (height > 0)
                tracks.Add(new VideoTrack(id, height, width, codec, title));
        }

        // Ignore selected-state updates; rebuild only when the available format
        // set changes, preventing the user's chosen quality from snapping back.
        var signature = string.Join("|", tracks
            .OrderBy(track => track.Height)
            .ThenBy(track => track.Id)
            .Select(track => $"{track.Id}:{track.Height}:{track.Width}:{track.Codec}"));

        if (signature == _trackSignature)
            return;

        _trackSignature = signature;
        _videoTracks.Clear();
        _videoTracks.AddRange(tracks.OrderByDescending(track => track.Height).ThenBy(track => track.Id));

        var previous = _selectedQuality;
        if (previous == "Auto" || !_videoTracks.Any(track => $"{track.Height}p" == previous))
            previous = "Auto";
        RebuildQualityBox(previous);
    }

    private void RebuildQualityBox(string selected)
    {
        _isRebuildingQualityBox = true;
        _qualityBox.RemoveAll();
        _qualityBox.AppendText("Auto");

        foreach (var height in _videoTracks
                     .Select(track => track.Height)
                     .Where(height => height > 0)
                     .Distinct()
                     .OrderByDescending(height => height))
        {
            _qualityBox.AppendText($"{height}p");
        }

        var labels = new List<string> { "Auto" };
        labels.AddRange(_videoTracks.Select(track => track.Height).Distinct().OrderByDescending(height => height).Select(height => $"{height}p"));
        var index = labels.IndexOf(selected);
        _qualityBox.Active = index >= 0 ? index : 0;
        _selectedQuality = _qualityBox.ActiveText ?? "Auto";
        _isRebuildingQualityBox = false;
    }

    private void OnKeyPress(object sender, KeyPressEventArgs args)
    {
        var key = args.Event.Key;

        // Fullscreen shortcuts work even while the URL field is focused.
        if (key == Gdk.Key.Escape && _isFullscreen)
        {
            ToggleFullscreen();
            args.RetVal = true;
            return;
        }

        if (key == Gdk.Key.F11)
        {
            ToggleFullscreen();
            args.RetVal = true;
            return;
        }

        // Do not steal Space or arrow keys while the user is editing a URL.
        if (_urlEntry.HasFocus)
            return;

        switch (key)
        {
            case Gdk.Key.space:
                if (_isLoaded)
                {
                    _ = TogglePauseAsync();
                    args.RetVal = true;
                }
                return;

            case Gdk.Key.Up:
                _ = AdjustVolumeAsync(5);
                args.RetVal = true;
                return;

            case Gdk.Key.Down:
                _ = AdjustVolumeAsync(-5);
                args.RetVal = true;
                return;

            case Gdk.Key.Right:
                if (_isLoaded)
                {
                    _ = SeekRelativeAsync(5);
                    args.RetVal = true;
                }
                return;

            case Gdk.Key.Left:
                if (_isLoaded)
                {
                    _ = SeekRelativeAsync(-5);
                    args.RetVal = true;
                }
                return;
        }
    }

    private async Task AdjustVolumeAsync(double change)
    {
        if (!_player.IsReady)
            return;

        var volume = Math.Clamp(_volumeScale.Value + change, 0, 100);
        _isUpdatingVolume = true;
        _volumeScale.Value = volume;
        _volumeValueLabel.Text = $"{Math.Round(volume):0}%";
        _isUpdatingVolume = false;

        try
        {
            await _player.SetVolumeAsync(volume);
            if (_isMuted && volume > 0)
                await _player.SetMuteAsync(false);

            SetStatus($"Volume: {Math.Round(volume):0}%");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change volume: {ex.Message}");
        }
    }

    private async Task SeekRelativeAsync(double changeSeconds)
    {
        if (!_isLoaded || _durationSeconds <= 0)
            return;

        // Update the local position immediately so repeated key presses build
        // on the last requested position, even before mpv reports time-pos.
        var target = Math.Clamp(_seekBar.Value + changeSeconds, 0, _durationSeconds);
        _isUpdatingSeekBar = true;
        _seekBar.Value = target;
        _isUpdatingSeekBar = false;
        _currentTimeLabel.Text = FormatTime(target);

        await SeekToAsync(target);
        SetStatus(changeSeconds > 0 ? "Forward 5 seconds." : "Backward 5 seconds.");
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            Unfullscreen();
            _isFullscreen = false;
            _fullscreenButton.Label = "Fullscreen";
        }
        else
        {
            Fullscreen();
            _isFullscreen = true;
            _fullscreenButton.Label = "Windowed";
        }
    }

    private void SetStatus(string message)
    {
        // mpv IPC and asynchronous continuations may run off the GTK thread.
        GLib.Idle.Add(() =>
        {
            _statusLabel.Text = message;
            return false;
        });
    }

    private static bool TryReadDouble(JsonElement value, out double number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number);
    }

    private static int ReadInt(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetInt32()
            : 0;
    }

    private static string ReadString(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss")
            : time.ToString(@"m\:ss");
    }

    private void ApplyTheme()
    {
        const string cssText = """
            window {
                background-color: #111318;
                color: #f1f3f5;
            }
            #BrandLabel {
                color: #f7f8fa;
                font-size: 18px;
                font-weight: 700;
            }
            #VideoTitle {
                color: #e7eaf0;
                font-size: 14px;
                font-weight: 600;
            }
            #UrlEntry, entry, combobox, button {
                color: #f1f3f5;
                background-color: #1b1f27;
                border: 1px solid #353b46;
                border-radius: 9px;
                padding: 8px 12px;
                min-height: 20px;
            }
            #UrlEntry {
                background-color: #191d24;
            }
            button:hover {
                background-color: #292f3a;
            }
            #PlayButton {
                background-color: #456fc4;
                border-color: #456fc4;
                font-weight: 700;
                padding-left: 20px;
                padding-right: 20px;
            }
            #PlayButton:hover {
                background-color: #527fd8;
            }
            #VideoHost {
                background-color: #050608;
                border: 1px solid #292e37;
                border-radius: 8px;
            }
            #PlaybackControls {
                color: #dce1e8;
            }
            #StatusLabel {
                color: #9ba4b1;
                font-size: 11px;
            }
            scale trough {
                background-color: #303642;
                border-radius: 4px;
                min-height: 5px;
            }
            scale highlight {
                background-color: #79a5f5;
                border-radius: 4px;
            }
            scale slider {
                background-color: #dfe8fa;
                border: 1px solid #79a5f5;
                min-width: 12px;
                min-height: 12px;
            }
            """;

        var provider = new CssProvider();
        provider.LoadFromData(cssText);
        StyleContext.AddProviderForScreen(Gdk.Screen.Default, provider, 800);
    }

    private static class X11Native
    {
        [System.Runtime.InteropServices.DllImport("libgtk-3.so.0",
            EntryPoint = "gtk_widget_get_window",
            CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern IntPtr GtkWidgetGetWindow(IntPtr widget);

        [System.Runtime.InteropServices.DllImport("libgdk-3.so.0",
            EntryPoint = "gdk_x11_window_get_xid",
            CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern UIntPtr GdkX11WindowGetXid(IntPtr gdkWindow);

        public static ulong GetWindowId(IntPtr widget)
        {
            var gdkWindow = GtkWidgetGetWindow(widget);
            return gdkWindow == IntPtr.Zero ? 0 : GdkX11WindowGetXid(gdkWindow).ToUInt64();
        }
    }
}
