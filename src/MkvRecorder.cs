using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace V380NVRRecorder.src;

/// <summary>
/// Records the live H.265 RTSP stream to .mkv files using ffmpeg with zero transcoding.
/// Uses ffmpeg's built-in segment muxer to write 3-minute .mkv segments directly to disk.
/// No temporary files, no named pipes - ffmpeg reads directly from the local RTSP server.
/// </summary>
public sealed class MkvRecorder : IHostedService, IDisposable
{
    private readonly ILogger<MkvRecorder> _logger;
    private readonly string _storageLocation;
    private readonly bool _enabled;
    private readonly object _lock = new();
    private Process _recorder;
    private CancellationTokenSource _rotationCts;
    private volatile bool _recording;
    private int _segmentCount;
    private readonly Action<bool> _onRecordingStateChanged;

    public bool IsRecording
    {
        get { lock (_lock) return _recording; }
    }

    public bool IsEnabled
    {
        get { return _enabled; }
    }

    public MkvRecorder(ILogger<MkvRecorder> logger, Action<bool> onRecordingStateChanged)
    {
        _onRecordingStateChanged = onRecordingStateChanged;
        _logger = logger;
        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        _storageLocation = "";
        _enabled = false;

        if (File.Exists(configPath))
        {
            try
            {
                var json = File.ReadAllText(configPath);
                var config = JsonSerializer.Deserialize<AppConfig>(json);
                if (config?.nvr?.storageLocation != null)
                {
                    _storageLocation = config.nvr.storageLocation.Trim();
                    _enabled = !string.IsNullOrEmpty(_storageLocation) && Directory.Exists(_storageLocation);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("[RECORD] Failed to read config.json: {Error}", ex.Message);
            }
        }

        if (!_enabled && !string.IsNullOrEmpty(_storageLocation))
            _logger.LogWarning("[RECORD] Storage path does not exist: {Path}", _storageLocation);
        else if (!_enabled)
            _logger.LogInformation("[RECORD] Recording disabled - no storage location configured");
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_enabled)
            _logger.LogInformation("[RECORD] MkvRecorder ready - waiting for start command");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        StopRecording();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Start recording. Spawns a single ffmpeg process that reads from the local RTSP server
    /// and writes .mkv segments (3 min each) directly to the configured storage.
    /// </summary>
    public bool StartRecording()
    {
        lock (_lock)
        {
            if (_recording)
            {
                _logger.LogDebug("[RECORD] Already recording, ignoring start request");
                return false;
            }

            if (!_enabled)
            {
                _logger.LogWarning("[RECORD] Cannot start: recording not enabled (storage missing or empty)");
                return false;
            }

            _recording = true;
            _segmentCount = 0;

            // Ensure output directory exists
            if (!Directory.Exists(_storageLocation))
            {
                try { Directory.CreateDirectory(_storageLocation); }
                catch (Exception ex)
                {
                    _logger.LogError("[RECORD] Failed to create storage directory: {Error}", ex.Message);
                    _recording = false;
                    return false;
                }
            }

            // Start ffmpeg: reads RTSP directly, outputs .mkv segments (3 min each)
            // -c copy = zero transcoding (streams copied directly)
            // -f segment = split into segments
            // -segment_time 180 = 3 minutes per segment
            // -strftime 1 = use timestamp in filename (YYYYMMDD-HHmmSS)
            // -reset_timestamps 1 = reset timestamps for each segment
            _recorder = StartFfmpegProcess(
                $"-hide_banner -loglevel warning " +
                $"-rtsp_transport tcp " +
                $"-i \"rtsp://127.0.0.1:8554/live\" " +
                $"-c copy " +
                $"-f segment " +
                $"-segment_time 180 " +
                $"-segment_format matroska " +
                $"-strftime 1 " +
                $"-reset_timestamps 1 " +
                $"\"{_storageLocation}/recording_%Y%m%d-%H%M%S.mkv\""
            );
            if (_recorder == null)
            {
                _recording = false;
                return false;
            }

            // Start segment rotation monitoring
            _rotationCts = new CancellationTokenSource();
            _ = Task.Run(() => MonitorSegments(_rotationCts.Token));

            // Only notify state change AFTER ffmpeg is confirmed running
            _onRecordingStateChanged?.Invoke(true);

            _logger.LogInformation("[RECORD] Recording started - storage: {Storage}", _storageLocation);
            return true;
        }
    }

    /// <summary>
    /// Monitor segment files. With -strftime, ffmpeg creates files with timestamps
    /// directly (e.g., recording_20261217-040600.mkv), no renaming needed.
    /// We just count segments and log completion.
    /// </summary>
    private void MonitorSegments(CancellationToken ct)
    {
        try
        {
            int lastCount = 0;
            while (!ct.IsCancellationRequested)
            {
                Thread.Sleep(10000);

                // Count .mkv files in storage directory
                var mkvFiles = Directory.GetFiles(_storageLocation, "recording_*.mkv");
                int currentCount = mkvFiles.Length;

                if (currentCount > lastCount)
                {
                    _segmentCount = currentCount;
                    var newestFile = mkvFiles.OrderByDescending(f => f).First();
                    _logger.LogInformation("[RECORD] Segment {_SegmentCount} created: {File}", _segmentCount, Path.GetFileName(newestFile));
                    lastCount = currentCount;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("[RECORD] Segment monitor cancelled");
        }
        catch (Exception)
        {
            _logger.LogError("[RECORD] Segment monitor error");
        }
    }

    /// <summary>
    /// Stop recording. Kills the ffmpeg process.
    /// </summary>
    public void StopRecording()
    {
        lock (_lock)
        {
            if (!_recording) return;
            _recording = false;
            _onRecordingStateChanged?.Invoke(false);

            _logger.LogInformation("[RECORD] Stopping recording...");

            // Stop ffmpeg
            StopAndDisposeProcess(_recorder);
            _recorder = null;

            // Cancel segment monitor
            _rotationCts?.Cancel();
            _rotationCts?.Dispose();
            _rotationCts = null;

            _logger.LogInformation("[RECORD] Recording stopped");
        }
    }

    private Process StartFfmpegProcess(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                _logger.LogDebug("[RECORD] {Data}", e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                _logger.LogDebug("[RECORD] {Data}", e.Data);
        };
        proc.Exited += (_, _) =>
        {
            _logger.LogDebug("[RECORD] ffmpeg exited with code {Code}", proc.ExitCode);
        };

        try
        {
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _logger.LogInformation("[RECORD] ffmpeg started (PID: {Pid}) - {Args}", proc.Id, arguments.Substring(0, Math.Min(80, arguments.Length)));
            return proc;
        }
        catch (Exception)
        {
            _logger.LogError("[RECORD] Failed to start ffmpeg");
            return null;
        }
    }

    private static void StopAndDisposeProcess(Process proc)
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(true);
                proc.WaitForExit(3000);
            }
        }
        catch { }
        proc.Dispose();
    }

    public void Dispose()
    {
        StopRecording();
    }
}
