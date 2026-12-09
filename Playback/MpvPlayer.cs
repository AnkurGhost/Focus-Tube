using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace QuietTube.Playback;

/// <summary>
/// Owns an embedded mpv process and communicates with it over mpv's
/// newline-delimited JSON IPC socket.
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    private Process? _process;
    private Socket? _socket;
    private NetworkStream? _stream;
    private Task? _readTask;
    private Task? _stderrTask;
    private string? _socketPath;
    private bool _disposed;

    public bool IsReady => _stream is not null && _process is { HasExited: false };

    public event Action<string, JsonElement>? PropertyChanged;
    public event Action<string>? ErrorReported;
    public event Action? FileLoaded;

    public async Task StartAsync(ulong parentWindowId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_process is not null)
            return;

        _socketPath = Path.Combine(Path.GetTempPath(), $"quiettube-{Environment.ProcessId}.sock");
        TryDeleteSocketFile();

        var startInfo = new ProcessStartInfo
        {
            FileName = "mpv",
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        // A GTK X11 widget ID is passed directly; no external mpv window appears.
        AddArgument(startInfo, $"--wid={parentWindowId}");
        AddArgument(startInfo, "--idle=yes");
        AddArgument(startInfo, "--force-window=yes");
        AddArgument(startInfo, "--no-terminal");
        AddArgument(startInfo, $"--input-ipc-server={_socketPath}");
        AddArgument(startInfo, "--keep-open=yes");
        AddArgument(startInfo, "--speed=1.0");
        AddArgument(startInfo, "--volume=100");
        AddArgument(startInfo, "--mute=no");
        AddArgument(startInfo, "--osc=no");
        AddArgument(startInfo, "--osd-level=0");
        AddArgument(startInfo, "--input-default-bindings=no");
        AddArgument(startInfo, "--input-vo-keyboard=no");
        AddArgument(startInfo, "--hwdec=auto-safe");
        AddArgument(startInfo, "--ytdl=yes");
        AddArgument(startInfo, "--script-opts=ytdl_hook-all_formats=yes,ytdl_hook-force_all_formats=yes");
        AddArgument(startInfo, "--msg-level=all=warn");

        try
        {
            _process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start mpv.");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Could not start mpv. Install it with: sudo pacman -S mpv", ex);
        }

        _stderrTask = ReadStandardErrorAsync(_process, _shutdown.Token);

        // mpv creates its IPC socket shortly after starting.
        var connected = false;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            _shutdown.Token.ThrowIfCancellationRequested();

            if (_process.HasExited)
                throw new InvalidOperationException("mpv exited before its IPC socket was ready. Check that XWayland is available.");

            try
            {
                _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await _socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), _shutdown.Token);
                connected = true;
                break;
            }
            catch (SocketException)
            {
                _socket?.Dispose();
                _socket = null;
            }

            await Task.Delay(100, _shutdown.Token);
        }

        if (!connected || _socket is null)
            throw new TimeoutException("Timed out connecting to mpv. Please check the mpv installation.");

        _stream = new NetworkStream(_socket, ownsSocket: false);
        _readTask = ReadMessagesAsync(_stream, _shutdown.Token);

        await SendCommandAsync("observe_property", 1, "time-pos");
        await SendCommandAsync("observe_property", 2, "duration");
        await SendCommandAsync("observe_property", 3, "pause");
        await SendCommandAsync("observe_property", 4, "media-title");
        await SendCommandAsync("observe_property", 5, "track-list");
        await SendCommandAsync("observe_property", 6, "core-idle");
        await SendCommandAsync("observe_property", 7, "speed");
        await SendCommandAsync("observe_property", 8, "volume");
        await SendCommandAsync("observe_property", 9, "mute");
    }

    public Task LoadAsync(string normalizedUrl) =>
        SendCommandAsync("loadfile", normalizedUrl, "replace");

    public Task TogglePauseAsync(bool currentlyPaused) =>
        SetPauseAsync(!currentlyPaused);

    public Task SetPauseAsync(bool paused) =>
        SendCommandAsync("set_property", "pause", paused);

    public Task SeekAsync(double seconds) =>
        SendCommandAsync("seek", Math.Max(0, seconds), "absolute+exact");

    public Task SelectVideoTrackAsync(int trackId) =>
        SendCommandAsync("set_property", "vid", trackId);

    public Task SelectAutoQualityAsync() =>
        SendCommandAsync("set_property", "vid", "auto");

    /// <summary>
    /// Changes playback rate without reloading the current media. mpv applies
    /// this to the existing playback session, so the current timestamp is kept.
    /// </summary>
    public Task SetSpeedAsync(double speed)
    {
        if (!double.IsFinite(speed) || speed < 0.25 || speed > 3.0)
            throw new ArgumentOutOfRangeException(nameof(speed), "Playback speed must be between 0.25× and 3×.");

        return SendCommandAsync("set_property", "speed", speed);
    }

    /// <summary>
    /// Sets the playback volume in mpv's normal 0–100 percent range.
    /// This changes the current audio level without reloading the video.
    /// </summary>
    public Task SetVolumeAsync(double volume)
    {
        if (!double.IsFinite(volume) || volume < 0 || volume > 100)
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 100 percent.");

        return SendCommandAsync("set_property", "volume", volume);
    }

    public Task SetMuteAsync(bool muted) =>
        SendCommandAsync("set_property", "mute", muted);

    private async Task SendCommandAsync(params object[] command)
    {
        var stream = _stream ?? throw new InvalidOperationException("The player is not ready yet.");
        var json = JsonSerializer.Serialize(new { command }) + "\n";
        var bytes = Encoding.UTF8.GetBytes(json);

        await _writeLock.WaitAsync(_shutdown.Token);
        try
        {
            await stream.WriteAsync(bytes, _shutdown.Token);
            await stream.FlushAsync(_shutdown.Token);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadMessagesAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
            bufferSize: 4096, leaveOpen: true);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                    break;

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;

                    if (root.TryGetProperty("event", out var eventElement))
                    {
                        var eventName = eventElement.GetString();
                        if (eventName == "property-change" &&
                            root.TryGetProperty("name", out var nameElement) &&
                            root.TryGetProperty("data", out var dataElement))
                        {
                            PropertyChanged?.Invoke(nameElement.GetString() ?? string.Empty, dataElement.Clone());
                        }
                        else if (eventName == "file-loaded")
                        {
                            FileLoaded?.Invoke();
                        }
                        else if (eventName == "end-file" &&
                                 root.TryGetProperty("reason", out var reason) &&
                                 reason.GetString() == "error")
                        {
                            ErrorReported?.Invoke("The video could not be loaded. It may be unavailable, private, or require an updated yt-dlp version.");
                        }
                    }
                    else if (root.TryGetProperty("error", out var errorElement))
                    {
                        var error = errorElement.GetString();
                        if (!string.IsNullOrEmpty(error) && error != "success")
                            ErrorReported?.Invoke($"mpv: {error}");
                    }
                }
                catch (JsonException)
                {
                    // Ignore malformed or partial IPC messages and keep the player alive.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            if (!cancellationToken.IsCancellationRequested)
                ErrorReported?.Invoke("The connection to mpv was lost.");
        }
    }

    private async Task ReadStandardErrorAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await process.StandardError.ReadLineAsync(cancellationToken);
                if (line is null)
                    break;

                if (line.Contains("[error]", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                {
                    ErrorReported?.Invoke(line.Trim());
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Shutdown closes the redirected stream.
        }
    }

    private static void AddArgument(ProcessStartInfo startInfo, string argument) =>
        startInfo.ArgumentList.Add(argument);

    private void TryDeleteSocketFile()
    {
        if (_socketPath is null)
            return;

        try
        {
            if (File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch (IOException)
        {
            // A stale socket can be removed on the next launch if it remains busy.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _shutdown.Cancel();

        try
        {
            if (_stream is not null)
            {
                var quit = Encoding.UTF8.GetBytes("{\"command\":[\"quit\"]}\n");
                _stream.Write(quit, 0, quit.Length);
                _stream.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // mpv may already have exited.
        }

        try
        {
            if (_process is { HasExited: false } && !_process.WaitForExit(1200))
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Process was already stopped.
        }

        _stream?.Dispose();
        _socket?.Dispose();
        _process?.Dispose();
        TryDeleteSocketFile();
        _writeLock.Dispose();
        _shutdown.Dispose();
    }
}
