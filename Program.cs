using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using V380NVRRecorder.src;

var baseDirectory = AppContext.BaseDirectory;
var configPath = Path.Combine(baseDirectory, "config.json");

// Check for --debug flag (separate from mode detection)
bool debugFlag = args.Any(a => a.ToLowerInvariant() == "--debug");

// CLI mode requires ALL FOUR required args: --id, --ip, --username, --password
bool hasId = args.Any(a => a.ToLowerInvariant() == "--id");
bool hasIp = args.Any(a => a.ToLowerInvariant() == "--ip");
bool hasUsername = args.Any(a => a.ToLowerInvariant() == "--username");
bool hasPassword = args.Any(a => a.ToLowerInvariant() == "--password");
bool useCliArgs = hasId && hasIp && hasUsername && hasPassword;

bool useConfigFile = false;
bool webOnlyMode = false;

if (useCliArgs)
{
    Console.Error.WriteLine("[V380] Using command-line arguments");
}
else if (args.Contains("--help") || args.Contains("-h") || args.Contains("/?"))
{
    PrintHelp();
    return;
}
else if (args.Contains("--discover") || args.Contains("-d"))
{
    using var discovery = new DeviceDiscovery();
    var devices = discovery.Discover();
    foreach (var dev in devices)
    {
        Console.Error.WriteLine($" ID:  {dev.DevId}\n IP:  {dev.Ip}\n MAC: {dev.Mac}\n");
    }
    return;
}
else
{
    // Not CLI mode: check for config.json
    if (File.Exists(configPath))
    {
        useConfigFile = true;
        Console.Error.WriteLine("[V380] Loading configuration from config.json");
    }
    else
    {
        webOnlyMode = true;
        Console.Error.WriteLine("[V380] No arguments and no config.json found. Starting web-only configuration mode.");
    }
}

// debugFlag can be set in any mode; default is release (false)
var debug = debugFlag;

// Parse config or args to determine HTTP/HTTPS ports
int httpPort = 8080;
int httpsPort = 443;
bool enableHttp = true;

if (useConfigFile)
{
    try
    {
        var json = File.ReadAllText(configPath);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json);
        if (cfg?.stream?.httpPort > 0)
            httpPort = cfg.stream.httpPort;
        if (cfg?.stream?.httpsPort > 0)
            httpsPort = cfg.stream.httpsPort;
        if (cfg?.stream?.enableHttp == false)
            enableHttp = false;
    }
    catch { }
}
else if (useCliArgs)
{
    httpPort = ArgParser.GetArg(args, "--http-port", 8080);
    httpsPort = ArgParser.GetArg(args, "--https-port", 443);
    enableHttp = !args.Contains("--no-http");
}
else
{
    // Default for Linux deployments: HTTPS on 443, no HTTP
    if (OperatingSystem.IsLinux())
    {
        httpsPort = 443;
        enableHttp = false;
    }
}

var builder = WebApplication.CreateBuilder(args);

// HTTPS Configuration - read from config.json first, then appsettings.json/env
// (httpsPort may be overridden by config/appsettings below)
X509Certificate2 serverCertificate = null;

try
{
    // 1. Try config.json (persisted via web UI)
    string certPath = "";
    string certPassword = "";
    if (File.Exists(configPath))
    {
        try
        {
            var json = File.ReadAllText(configPath);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json);
            if (cfg?.https != null)
            {
                certPath = cfg.https.certPath ?? "";
                certPassword = cfg.https.certPassword ?? "";
                if (cfg.https.port > 0) httpsPort = cfg.https.port;
            }
        }
        catch { }
    }

    // 2. Fall back to appsettings.json / environment variables (higher precedence for container deployments)
    var httpsConfig = builder.Configuration.GetSection("Https");
    if (!string.IsNullOrEmpty(httpsConfig["CertPath"])) certPath = httpsConfig["CertPath"];
    if (!string.IsNullOrEmpty(httpsConfig["CertPassword"])) certPassword = httpsConfig["CertPassword"];
    var httpsPortStr = httpsConfig["Port"];
    if (!string.IsNullOrEmpty(httpsPortStr) && int.TryParse(httpsPortStr, out var parsedPort))
        httpsPort = parsedPort;

    var streamConfig = builder.Configuration.GetSection("Stream");
    var streamHttpsPortStr = streamConfig["HttpsPort"];
    if (!string.IsNullOrEmpty(streamHttpsPortStr) && int.TryParse(streamHttpsPortStr, out var streamHttpsPort))
        httpsPort = streamHttpsPort;
    var enableHttpStr = streamConfig["EnableHttp"];
    if (!string.IsNullOrEmpty(enableHttpStr) && bool.TryParse(enableHttpStr, out var enableHttpParsed))
        enableHttp = enableHttpParsed;

    if (!string.IsNullOrEmpty(certPath) && File.Exists(certPath))
    {
        serverCertificate = X509CertificateLoader.LoadPkcs12FromFile(certPath, certPassword, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
        Console.Error.WriteLine($"[HTTPS] Loaded certificate from {certPath}");
    }
    else
    {
        // Generate self-signed certificate with SANs for localhost and LAN IPs
        serverCertificate = GenerateSelfSignedCertificate();
        Console.Error.WriteLine($"[HTTPS] Generated self-signed certificate (no PFX found at {certPath})");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[HTTPS] Certificate setup failed: {ex.Message}. Falling back to HTTP only.");
    serverCertificate = null;
}

builder.WebHost.ConfigureKestrel(options =>
{
    // HTTP endpoint (conditionally enabled)
    if (enableHttp)
    {
        options.ListenAnyIP(httpPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
        });
        Console.Error.WriteLine($"[HTTP] HTTP enabled on port {httpPort}");
    }
    else
    {
        Console.Error.WriteLine($"[HTTP] HTTP disabled (HTTPS-only mode)");
    }

    // HTTPS endpoint (if certificate available)
    if (serverCertificate != null)
    {
        options.ListenAnyIP(httpsPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
            listenOptions.UseHttps(serverCertificate);
        });
        Console.Error.WriteLine($"[HTTPS] HTTPS enabled on port {httpsPort}");
    }
    else
    {
        Console.Error.WriteLine($"[HTTPS] HTTPS disabled - no valid certificate");
    }
});

builder.Services.AddDataProtection()
    .UseEphemeralDataProtectionProvider();

if (useConfigFile)
{
    try
    {
        var json = File.ReadAllText(configPath);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json);
        if (cfg?.stream?.debugLogging == true) debug = true;
    }
    catch { }
}

builder.Services.AddLogging(logging =>
{
    logging.ClearProviders();
    logging.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });

    logging.SetMinimumLevel(debug ? LogLevel.Debug : LogLevel.None);
});

if (debug)
{
    builder.Logging.AddFilter("Microsoft", LogLevel.Debug);
    builder.Logging.AddFilter("System", LogLevel.Debug);
}
else
{
    builder.Logging.AddFilter("Microsoft", LogLevel.None);
    builder.Logging.AddFilter("System", LogLevel.None);
}

// Determine output mode before Build() so we can register Go2rtc
string outputModeStr = useCliArgs ? ArgParser.GetArg(args, "--output", "rtsp") : "rtsp";
string sourceModeStr = useCliArgs ? ArgParser.GetArg(args, "--source", "lan") : "lan";
string qualityStr = useCliArgs ? ArgParser.GetArg(args, "--quality", "hd") : "hd";
bool noVideo = useCliArgs ? ArgParser.GetArg(args, "--no-video", false) : false;
int rtspPort = useCliArgs ? ArgParser.GetArg(args, "--rtsp-port", 8554) : 8554;

OutputMode outputMode = outputModeStr switch
{
    "audio" => OutputMode.Audio,
    "video" => OutputMode.Video,
    _ => OutputMode.Rtsp
};

// Register RTSP server first (so it starts before go2rtc)
if (outputMode == OutputMode.Rtsp && !webOnlyMode)
{
    builder.Services.AddSingleton<RtspServer>(sp =>
    {
        return new RtspServer(rtspPort, !noVideo);
    });
    builder.Services.AddHostedService(sp => sp.GetRequiredService<RtspServer>());
}

// Register go2rtc if output is rtsp (must be before Build())
if (outputMode == OutputMode.Rtsp && !webOnlyMode)
{
    builder.Services.AddSingleton<Go2rtcSidecar>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Go2rtcSidecar>());
}

// Register MKV recorder (enabled only if storage location is configured)
if (outputMode == OutputMode.Rtsp && !webOnlyMode)
{
    builder.Services.AddSingleton<MkvRecorder>(sp =>
    {
        var logger = sp.GetRequiredService<ILogger<MkvRecorder>>();
        var recorder = new MkvRecorder(logger, (isRecording) =>
        {
            try
            {
                if (File.Exists(configPath))
                {
                    var json = File.ReadAllText(configPath);
                    var config = JsonSerializer.Deserialize<AppConfig>(json);
                    if (config != null)
                    {
                        config.nvr.enableRecording = isRecording;
                        var options = new JsonSerializerOptions { WriteIndented = true };
                        var tempPath = configPath + ".tmp";
                        File.WriteAllText(tempPath, JsonSerializer.Serialize(config, options));
                        File.Move(tempPath, configPath, true);
                        logger.LogInformation("[CONFIG] Saved enableRecording={Enabled}", isRecording);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError("[CONFIG] Failed to save enableRecording: {Error}", ex.Message);
            }
        });
        return recorder;
    });
    builder.Services.AddHostedService(sp => sp.GetRequiredService<MkvRecorder>());
}

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});

// WebSocket proxy (only when go2rtc is running)
if (!webOnlyMode)
{
    app.UseMiddleware<WebSocketProxyMiddleware>();
}

var webPath = Path.Combine(baseDirectory, "web");

// Serve config.html as the default page in web-only mode
if (webOnlyMode)
{
    app.UseDefaultFiles(new DefaultFilesOptions
    {
        FileProvider = new PhysicalFileProvider(webPath),
        DefaultFileNames = new List<string> { "config.html" }
    });
}
else
{
    app.UseDefaultFiles(new DefaultFilesOptions
    {
        FileProvider = new PhysicalFileProvider(webPath),
        DefaultFileNames = new List<string> { "index.html" }
    });
}

var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".mkv"] = "video/x-matroska";

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(webPath),
    ContentTypeProvider = contentTypeProvider,
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.Append("Cache-Control", "no-cache, no-store");
        ctx.Context.Response.Headers.Append("Pragma", "no-cache");
    }
});

// Config management endpoints
app.MapGet("/api/config", () =>
{
    var cfg = new AppConfig();
    if (useConfigFile && File.Exists(configPath))
    {
        try
        {
            var json = File.ReadAllText(configPath);
            cfg = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }
        catch { }
    }
    return Results.Json(cfg);
});

app.MapPut("/api/config", async context =>
{
    try
    {
        using var reader = new StreamReader(context.Request.Body);
        var json = await reader.ReadToEndAsync();
        var newConfig = JsonSerializer.Deserialize<AppConfig>(json);

        if (newConfig == null)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid configuration" });
            return;
        }

        var tempPath = configPath + ".tmp";
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(tempPath, JsonSerializer.Serialize(newConfig, options));
        File.Move(tempPath, configPath, true);

        Console.Error.WriteLine("[CONFIG] Configuration saved. Restarting server...");
        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync("{\"status\":\"saved\",\"restart\":\"true\"}");

        // Stop go2rtc, Kestrel, RTSP (poll each with 5s timeout), then start new process, then exit
        _ = Task.Run(() =>
        {
            // Step 1: Prepare new process start info
            string exePath = "";
            string args = "";
            string workingDir = AppContext.BaseDirectory;
            try
            {
                var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
                exePath = currentProcess.MainModule?.FileName ?? Environment.ProcessPath;
                args = string.Join(" ", Environment.GetCommandLineArgs().Skip(1));
            }
            catch { }

            bool allStopped = true;

            // Step 2: Stop go2rtc (poll with 5s timeout)
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("go2rtc_win64"))
                    if (!p.HasExited) p.Kill(true);
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("go2rtc"))
                    if (!p.HasExited) p.Kill(true);
                for (int i = 0; i < 50; i++)
                {
                    var anyRunning = System.Diagnostics.Process.GetProcessesByName("go2rtc_win64").Any(p => !p.HasExited) ||
                                     System.Diagnostics.Process.GetProcessesByName("go2rtc").Any(p => !p.HasExited);
                    if (!anyRunning) break;
                    Thread.Sleep(100);
                    if (i == 49) allStopped = false;
                }
            }
            catch { allStopped = false; }

            // Step 3: Stop Kestrel (poll with 5s timeout)
            if (allStopped)
            {
                try
                {
                    var server = app.Services.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>();
                    if (server != null)
                    {
                        var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        server.StopAsync(stopCts.Token).GetAwaiter().GetResult();
                    }
                    else allStopped = false;
                }
                catch (OperationCanceledException)
                {
                    allStopped = false;
                }
                catch { allStopped = false; }
            }

            // Step 4: Stop RTSP server (poll with 5s timeout)
            if (allStopped)
            {
                try
                {
                    var rtspServer = app.Services.GetService<RtspServer>();
                    if (rtspServer != null)
                    {
                        rtspServer.Dispose();
                        for (int i = 0; i < 50; i++) Thread.Sleep(100);
                    }
                    else allStopped = false;
                }
                catch { allStopped = false; }
            }

            // Step 5: Start new process only if all services stopped
            if (allStopped && !string.IsNullOrEmpty(exePath))
            {
                try
                {
                    var startInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args,
                        WorkingDirectory = workingDir,
                        UseShellExecute = false
                    };
                    System.Diagnostics.Process.Start(startInfo);
                }
                catch { }
            }

            // Step 6: Exit application
            Thread.Sleep(500);
            try
            {
                var appLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
                appLifetime.StopApplication();
            }
            catch { Environment.Exit(0); }
        });
    }
    catch
    {
        context.Response.StatusCode = 500;
        await context.Response.WriteAsync("Internal server error");
    }
});

// Status endpoint
app.MapGet("/api/status", () =>
{
    if (webOnlyMode)
    {
        return Results.Json(new
        {
            services = new
            {
                webSocket = new { running = false },
                rtsp = new { running = false },
                go2rtc = new { running = false },
                mkvRecorder = new { running = false, recording = false }
            }
        });
    }

    var recorder = app.Services.GetService<MkvRecorder>();
    var recorderEnabled = recorder?.IsEnabled ?? false;
    var recorderStatus = recorderEnabled
        ? new { running = true, recording = recorder.IsRecording }
        : new { running = false, recording = false };

    return Results.Json(new
    {
        services = new
        {
            rtsp = new { running = true },
            webSocket = new { running = true },
            go2rtc = new { running = true },
            mkvRecorder = recorderStatus
        }
    });
});

// Recording toggle endpoint
app.MapPost("/api/recording", async context =>
{
    if (webOnlyMode)
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsync("Service not available");
        return;
    }

    var recorder = app.Services.GetService<MkvRecorder>();
    if (recorder == null)
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsync("Recorder not available");
        return;
    }

    using var reader = new StreamReader(context.Request.Body);
    var body = await reader.ReadToEndAsync();
    var action = body.ToLowerInvariant().Contains("start") ? "start" : "stop";

    if (action == "start")
    {
        var result = recorder.StartRecording();
        if (result)
            context.Response.StatusCode = 200;
        else
            context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { recording = recorder.IsRecording });
    }
    else
    {
        recorder.StopRecording();
        context.Response.StatusCode = 200;
        await context.Response.WriteAsJsonAsync(new { recording = recorder.IsRecording });
    }
});

// Recordings page route
app.MapGet("/recordings", () =>
{
    var filePath = Path.Combine(webPath, "recordings.html");
    if (File.Exists(filePath))
    {
        return Results.File(filePath, "text/html");
    }
    return Results.NotFound();
});

// Config page route
app.MapGet("/config", () =>
{
    var filePath = Path.Combine(webPath, "config.html");
    if (File.Exists(filePath))
    {
        return Results.File(filePath, "text/html");
    }
    return Results.NotFound();
});

// WebRTC signaling proxy (only when go2rtc is running)
if (!webOnlyMode)
{
    app.MapPost("/api/webrtc", async context =>
    {
        var src = context.Request.Query["src"];
        if (string.IsNullOrEmpty(src))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsync("Missing src query parameter");
            return;
        }

        var go2rtcUrl = $"http://127.0.0.1:1984/api/webrtc?src={Uri.EscapeDataString(src)}";
        using var client = new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(10);

        var content = new StreamContent(context.Request.Body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/sdp");

        // Retry logic for go2rtc startup
        const int maxRetries = 10;
        const int retryDelayMs = 500;
        
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                var response = await client.PostAsync(go2rtcUrl, content);
                var body = await response.Content.ReadAsStringAsync();
                context.Response.StatusCode = (int)response.StatusCode;
                context.Response.ContentType = "application/sdp";
                await context.Response.WriteAsync(body);
                return;
            }
            catch (Exception ex)
            {
                if (attempt == maxRetries - 1)
                {
                    Console.Error.WriteLine($"[WebRTC] go2rtc unreachable at {go2rtcUrl} after {maxRetries} attempts: {ex.Message}");
                    context.Response.StatusCode = 502;
                    context.Response.ContentType = "text/plain";
                    await context.Response.WriteAsync($"go2rtc unreachable at {go2rtcUrl}: {ex.Message}");
                    return;
                }
                await Task.Delay(retryDelayMs);
            }
        }
    });

    // go2rtc HTTP reverse proxy (for web UI, API, stream.html - avoids mixed content on HTTPS)
    app.Map("/go2rtc/{**path}", async context =>
    {
        var path = context.Request.RouteValues["path"]?.ToString() ?? "";
        var query = context.Request.QueryString.ToString();
        var go2rtcUrl = $"http://127.0.0.1:1984/{path}{query}";
        
        using var client = new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        
        var requestMessage = new HttpRequestMessage(new HttpMethod(context.Request.Method), go2rtcUrl);
        
        // Copy headers
        foreach (var header in context.Request.Headers)
        {
            if (!header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }
        }
        
        // Copy body for POST/PUT
        if (context.Request.Method == "POST" || context.Request.Method == "PUT" || context.Request.Method == "PATCH")
        {
            requestMessage.Content = new StreamContent(context.Request.Body);
            if (context.Request.ContentType != null)
                requestMessage.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(context.Request.ContentType);
        }

        try
        {
            var response = await client.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            
            // Copy response headers
            foreach (var header in response.Headers)
            {
                context.Response.Headers[header.Key] = header.Value.ToArray();
            }
            if (response.Content?.Headers != null)
            {
                foreach (var header in response.Content.Headers)
                {
                    context.Response.Headers[header.Key] = header.Value.ToArray();
                }
            }
            
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // Client disconnected
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[go2rtc proxy] Error: {ex.Message}");
            context.Response.StatusCode = 502;
            await context.Response.WriteAsync($"go2rtc proxy error: {ex.Message}");
        }
    });
}

// Recordings API endpoint
app.MapGet("/api/recordings", () =>
{
    var cfg = new AppConfig();
    if (File.Exists(configPath))
    {
        try
        {
            var json = File.ReadAllText(configPath);
            cfg = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }
        catch { }
    }

    var storageLocation = cfg.nvr?.storageLocation ?? "";
    var recordings = new List<object>();

    if (!string.IsNullOrEmpty(storageLocation) && Directory.Exists(storageLocation))
    {
        var files = Directory.GetFiles(storageLocation, "*.mkv", SearchOption.TopDirectoryOnly);
        foreach (var file in files.OrderByDescending(f => new FileInfo(f).CreationTimeUtc))
        {
            var info = new FileInfo(file);
            recordings.Add(new
            {
                name = info.Name,
                url = $"/recordings/file/{Uri.EscapeDataString(info.Name)}",
                sizeBytes = info.Length,
                createdUtc = info.CreationTimeUtc.ToString("o")
            });
        }
    }

    return Results.Json(new { recordings });
});

// Serve recording files
app.MapGet("/recordings/file/{fileName}", (string fileName) =>
{
    var cfg = new AppConfig();
    if (File.Exists(configPath))
    {
        try
        {
            var json = File.ReadAllText(configPath);
            cfg = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }
        catch { }
    }

    var storageLocation = cfg.nvr?.storageLocation ?? "";
    if (string.IsNullOrEmpty(storageLocation) || !Directory.Exists(storageLocation))
    {
        return Results.NotFound();
    }

    var requestedName = Uri.UnescapeDataString(fileName);
    var filePath = Path.Combine(storageLocation, requestedName);

    // Case-insensitive file lookup for Linux ext4 compatibility
    if (!File.Exists(filePath))
    {
        try
        {
            var files = Directory.GetFiles(storageLocation, "*.mkv", SearchOption.TopDirectoryOnly);
            var match = files.FirstOrDefault(f => 
                string.Equals(Path.GetFileName(f), requestedName, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                filePath = match;
            }
            else
            {
                return Results.NotFound();
            }
        }
        catch
        {
            return Results.NotFound();
        }
    }

    return Results.File(filePath, "video/x-matroska", enableRangeProcessing: true);
});

// Delete recording file
app.MapDelete("/api/recordings/delete/{fileName}", (string fileName) =>
{
    var cfg = new AppConfig();
    if (File.Exists(configPath))
    {
        try
        {
            var json = File.ReadAllText(configPath);
            cfg = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }
        catch { }
    }

    var storageLocation = cfg.nvr?.storageLocation ?? "";
    if (string.IsNullOrEmpty(storageLocation) || !Directory.Exists(storageLocation))
    {
        return Results.Json(new { success = false, error = "Storage not configured" });
    }

    var filePath = Path.Combine(storageLocation, Uri.UnescapeDataString(fileName));
    if (!File.Exists(filePath))
    {
        return Results.Json(new { success = false, error = "File not found" });
    }

    try
    {
        File.Delete(filePath);
        return Results.Json(new { success = true });
    }
    catch (Exception ex)
    {
        return Results.Json(new { success = false, error = ex.Message });
    }
});

// Log startup mode
var logger = app.Services.GetRequiredService<ILogger<Program>>();

if (webOnlyMode)
{
    var protocol = enableHttp ? "http" : "https";
    var webPort = enableHttp ? httpPort : httpsPort;
    logger.LogInformation("[V380] Web-only mode: configuration page at {Protocol}://localhost:{Port}", protocol, webPort);
    logger.LogInformation("[V380] Start the application with camera arguments or save config to enable streaming services.");
}
else
{
    if (enableHttp)
    {
        logger.LogInformation("[V380] HTTP server started on http://0.0.0.0:{Port}", httpPort);
        logger.LogInformation("[V380] Web UI: http://localhost:{Port}", httpPort);
    }
    if (serverCertificate != null)
    {
        logger.LogInformation("[V380] HTTPS server started on https://0.0.0.0:{Port}", httpsPort);
        logger.LogInformation("[V380] Web UI: https://localhost:{Port}", httpsPort);
    }
}

// Only start camera services if not in web-only mode
if (webOnlyMode)
{
    await app.RunAsync();
    return;
}

// Determine source mode and stream quality (output mode already determined above)
SourceStream sourceStream = sourceModeStr switch
{
    "cloud" => SourceStream.Cloud,
    _ => SourceStream.Lan
};

int streamQuality = qualityStr.Equals("sd", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

// Read camera config from args or config file
int id;
string ip;
int port;
string username;
string password;
string relayIp = "";

if (useConfigFile)
{
    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath));
    id = cfg.camera.id;
    ip = cfg.camera.ip;
    port = cfg.camera.port;
    username = cfg.camera.username;
    password = cfg.camera.password;
    if (cfg.camera.source == "cloud")
    {
        sourceStream = SourceStream.Cloud;
    }
}
else
{
    id = ArgParser.GetArg(args, "--id", 0);
    ip = ArgParser.GetArg(args, "--ip", "");
    port = ArgParser.GetArg(args, "--port", 8800);
    username = ArgParser.GetArg(args, "--username", "admin");
    password = ArgParser.GetArg(args, "--password", "");
}

RtspServer rtspServer = null;
if (outputMode == OutputMode.Rtsp)
{
    rtspServer = app.Services.GetRequiredService<RtspServer>();
}

// Cloud mode: resolve relay server
if (sourceStream == SourceStream.Cloud)
{
    relayIp = await DispatchRelayServer.GetServerIPAsync(id);
    if (string.IsNullOrEmpty(relayIp))
    {
        Console.Error.WriteLine("[V380] failed to get relay server");
    }
    Console.Error.WriteLine($"[V380] using relay server {relayIp}");
}

// Auto-start recording if enableRecording flag is true in config
if (useConfigFile && File.Exists(configPath))
{
    try
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath));
        if (cfg?.nvr?.enableRecording == true)
        {
            var recorder = app.Services.GetService<MkvRecorder>();
            if (recorder != null && recorder.IsEnabled)
            {
                var started = recorder.StartRecording();
                if (started)
                    logger.LogInformation("[RECORD] Auto-started recording on boot");
                else
                    logger.LogWarning("[RECORD] Auto-start failed - recorder not available");
            }
        }
    }
    catch (Exception ex)
    {
        logger.LogWarning("[RECORD] Failed to check auto-start config: {Error}", ex.Message);
    }
}

var client = new V380Client(
    sourceStream == SourceStream.Cloud ? relayIp : ip,
    port,
    (uint)id,
    username,
    password,
    sourceStream,
    outputMode,
    streamQuality
);

int shutdownRequested = 0;

void RequestShutdown(string reason)
{
    if (Interlocked.Exchange(ref shutdownRequested, 1) != 0)
        return;

    Console.Error.WriteLine($"[V380] Shutdown requested: {reason}");

    _ = Task.Run(async () =>
    {
        await Task.Delay(500);
        if (outputMode == OutputMode.Rtsp)
        {
            var rtspSrv = app.Services.GetService<RtspServer>();
            rtspSrv?.Dispose();
        }
        client.Dispose();
        Environment.Exit(0);
    });
}

Console.CancelKeyPress += (sender, e) =>
{
    e.Cancel = true;
    RequestShutdown("Ctrl+C");
};

AppDomain.CurrentDomain.ProcessExit += (sender, e) =>
{
    RequestShutdown("ProcessExit");
};

var runCts = new CancellationTokenSource();

var cameraTask = Task.Run(() =>
{
    try
    {
        client.Run(rtspServer, runCts.Token);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("[V380] Camera task cancelled");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[V380] Camera error: {ex.Message}");
    }
    finally
    {
        Console.Error.WriteLine("[V380] Camera stopped");
    }
});

var webTask = app.RunAsync();

await Task.WhenAny(cameraTask, webTask);

static void PrintHelp()
{
    Console.WriteLine(@"
╔════════════════════════════════════════════════════════════════╗
║                      V380NVR-Recorder                        ║
╚════════════════════════════════════════════════════════════════╝

DESCRIPTION:
  Decode and stream video/audio from V380 cameras. Supports local (LAN) and 
  cloud streaming, RTSP output, and browser-based 3-tile live view.

CONFIGURATION MODES:

  1. CLI Mode (command-line arguments):
     All four required arguments (--id, --ip, --username, --password) must be
     present to enter CLI mode.

  2. Config File Mode (config.json):
     Run without arguments. If config.json exists in the executable folder,
     it loads the configuration and starts all services.

  3. Web-Only Mode (configuration page):
     Run without arguments and without config.json. Starts only the web server
     at http://localhost:8080 with a configuration form. Save the form to
     create config.json and restart with all services enabled.

REQUIRED ARGUMENTS (CLI mode - all four required):
  --id <number>          Camera ID
  --ip <address>         Camera IP address (LAN mode)
  --username <string>    Camera username (default: admin)
  --password <string>    Camera password

CONNECTION OPTIONS:
  --port <number>        Camera port (default: 8800)
  --source <mode>        Source type: 'lan' or 'cloud' (default: lan)
                           lan   - Direct connection to camera IP
                           cloud - Connection via relay server

OUTPUT OPTIONS:
  --output <type>        Output type: 'video', 'audio', or 'rtsp' (default: rtsp)
                           video - Raw H.264/H.265 video to stdout (pipe to ffplay)
                           audio - Raw G.711 audio to stdout (pipe to ffplay)
                           rtsp  - RTSP stream server (default)

  --rtsp-port <number>   RTSP server port when output=rtsp (default: 8554)
  --quality <mode>       Stream quality: 'sd' or 'hd' (default: hd)
                           sd   - Lower bitrate/resolution
                           hd   - Higher quality, heavier stream

OTHER OPTIONS:
  --http-port <number>   HTTP server port (default: 8080)
  --https-port <number>  HTTPS server port (default: 443)
  --no-http              Disable HTTP, enable HTTPS-only mode
  --discover             Find camera devices on the local network
  --debug                Enable verbose debug logging
  --no-video             Audio-only RTSP (skip video output)
  --help                 Show this help message

EXAMPLES:

  1. Web-Only Mode (configuration page):
     V380NVR-Recorder
     → Open http://localhost:8080 in browser, configure camera, save

  2. Config File Mode:
     V380NVR-Recorder
     → Loads config.json from executable folder

  3. CLI Mode (RTSP streaming):
     V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100

  4. Video to stdout:
     V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100 --output video | ffplay -f h264 -i pipe:0

  5. Audio to stdout:
     V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100 --output audio | ffplay -f alaw -ar 8000 -ac 1 -i pipe:0

  6. Cloud streaming:
     V380NVR-Recorder --id 12345678 --username admin --password secret --source cloud

  7. Audio-only RTSP:
     V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100 --no-video

  8. Debug mode:
     V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100 --debug

ACCESS POINTS (when RTSP enabled):
  • RTSP stream:       rtsp://localhost:8554/live
  • Web UI (3-tile):   http://localhost:8080 (or https://localhost:443 in HTTPS-only mode)
  • go2rtc API:        http://localhost:1984
  • go2rtc WebRTC:     :8555 (TCP/UDP)

NOTES:
  • For cloud mode, IP address is auto-discovered from relay server
  • RTSP port can be accessed by any RTSP client (VLC, ffplay, etc.)
  • Web UI provides 3-tile 1920x1080 view from single 1920x3240 H.265 stream
  • config.json is created in the executable folder when saving via web UI

HTTPS CONFIGURATION:
  • appsettings.json: Set ""Https"": { ""CertPath"": ""/path/to/cert.pfx"", ""CertPassword"": ""password"", ""Port"": 443 }, ""Stream"": { ""HttpsPort"": 443, ""EnableHttp"": false }
  • Environment variables: HTTPS__CERTPATH, HTTPS__CERTPASSWORD, HTTPS__PORT, STREAM__HTTPSPORT, STREAM__ENABLEHTTP
  • Without PFX, a self-signed cert is generated with SANs for localhost, 127.0.0.1, ::1, and detected LAN IPs
  • Self-signed cert requires browser trust exception (click Advanced \u2192 Proceed)
  • Linux default: HTTPS-only on port 443 (HTTP disabled)
  ");
}

static X509Certificate2 GenerateSelfSignedCertificate()
{
    var sanBuilder = new SubjectAlternativeNameBuilder();
    sanBuilder.AddIpAddress(IPAddress.Loopback);
    sanBuilder.AddIpAddress(IPAddress.IPv6Loopback);
    sanBuilder.AddDnsName("localhost");

    // Detect LAN IPs
    try
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            {
                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork) // IPv4
                    {
                        sanBuilder.AddIpAddress(ip.Address);
                    }
                }
            }
        }
    }
    catch { }

    var distinguishedName = new X500DistinguishedName("CN=V380NVR-Recorder");
    using var rsa = RSA.Create(2048);
    var request = new CertificateRequest(distinguishedName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // Server Auth
    request.CertificateExtensions.Add(sanBuilder.Build());

    var now = DateTimeOffset.UtcNow;
    var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
    return cert;
}
