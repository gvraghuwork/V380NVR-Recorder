using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace V380NVRRecorder.src
{
    public class Go2rtcSidecar : IHostedService, IDisposable
    {
        private readonly ILogger<Go2rtcSidecar> _logger;
        private readonly IHostApplicationLifetime _appLifetime;
        private Process _process;
        private string _configFile;
        private readonly CancellationTokenSource _cts = new();

        public Go2rtcSidecar(ILogger<Go2rtcSidecar> logger, IHostApplicationLifetime appLifetime)
        {
            _logger = logger;
            _appLifetime = appLifetime;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var baseDir = AppContext.BaseDirectory;
            var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            var go2rtcName = isWindows ? "go2rtc_win64.exe" : "go2rtc_linux_arm64";
            var go2rtcPath = Path.Combine(baseDir, "tools", go2rtcName);

            if (!File.Exists(go2rtcPath))
            {
                _logger.LogError("go2rtc binary not found at {Path}", go2rtcPath);
                return;
            }

            if (!isWindows)
            {
                try
                {
                    var chmod = Process.Start(new ProcessStartInfo
                    {
                        FileName = "chmod",
                        Arguments = $"+x \"{go2rtcPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    chmod?.WaitForExit(2000);
                }
                catch { }
            }

            // Write config to temp file (on Linux RK3318 /tmp is tmpfs/ramdisk)
            var config = @"api:
  listen: ""127.0.0.1:1984""
  origin: ""*""
rtsp:
  listen: """"
webrtc:
  listen: "":8555""
streams:
  live: ""rtsp://127.0.0.1:8554/live""
log:
  level: ""error""";

            _configFile = Path.GetTempFileName();
            await File.WriteAllTextAsync(_configFile, config, cancellationToken);

            _logger.LogInformation("Starting go2rtc from {Path}", go2rtcPath);

            var psi = new ProcessStartInfo
            {
                FileName = go2rtcPath,
                Arguments = $"-config \"{_configFile}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = baseDir
            };

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            _process.OutputDataReceived += (_, e) => {
                if (!string.IsNullOrEmpty(e.Data))
                    _logger.LogDebug("[go2rtc] {Data}", e.Data);
            };

            _process.ErrorDataReceived += (_, e) => {
                if (!string.IsNullOrEmpty(e.Data))
                    _logger.LogWarning("[go2rtc] {Data}", e.Data);
            };

            _process.Exited += (_, _) => {
                _logger.LogWarning("go2rtc process exited with code {Code}", _process.ExitCode);
                // Do NOT stop application - let the restart logic handle it
            };

            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            _logger.LogInformation("go2rtc started (PID: {Pid})", _process.Id);

            // Wait a moment for go2rtc to load config
            await Task.Delay(500, cancellationToken);
            
            // Keep config file until shutdown (in case go2rtc reads lazily)
            // File deleted in StopAsync/Dispose
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Stopping go2rtc...");

            if (_process != null && !_process.HasExited)
            {
                try
                {
                    _process.Kill(true);
                    _process.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error stopping go2rtc");
                }
            }

            // Cleanup config file if still exists
            try { if (!string.IsNullOrEmpty(_configFile) && File.Exists(_configFile)) File.Delete(_configFile); } catch { }

            _cts.Cancel();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _cts.Dispose();
            _process?.Dispose();
            try { if (!string.IsNullOrEmpty(_configFile) && File.Exists(_configFile)) File.Delete(_configFile); } catch { }
        }
    }
}