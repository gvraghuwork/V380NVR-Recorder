# V380NVR-Recorder

It is a lightweight NVR Recorder developed in C# and ASP.NET, designed to run efficiently on constrained devices (Linux/Raspberry Pi). It decodes encrypted video and audio streams from V380 triple-lens cameras, exposing the stream via RTSP H.265. The decrypted stream supports native viewing on media players, and the default web interface allows for viewing and recording videos in efficient MKV format.

## Features Implemented (Latest Session)

- **HTTPS Support** — Kestrel listens on HTTP (8080) and HTTPS (8081 on Windows, 443 on Linux). Loads PFX from `appsettings.json` / `config.json` / environment variables. Auto-generates self-signed certificate with SANs (localhost, 127.0.0.1, ::1, detected LAN IPs) if no PFX found — no dev-certs tool required.
- **Linux HTTPS-Only Default** — On Linux, HTTP is disabled by default; HTTPS listens on port 443. Use `--no-http` on Windows for same behavior.
- **Mixed-Content Fix** — go2rtc web UI, WebRTC signaling, and WebSocket proxy all served via reverse proxy at `/go2rtc/**` over the same HTTPS port.
- **WebCodecs Compatibility** — VideoDecoder (H.265 playback) now works on LAN over HTTPS (`https://[SERVER_IP]:8081/recordings` on Windows, `https://[SERVER_IP]:443/recordings` on Linux).
- **Explicit MKV MIME Type** — `.mkv` mapped to `video/x-matroska` in static file middleware for Linux compatibility.
- **Case-Insensitive File Lookup** — Recording file serving uses `StringComparison.OrdinalIgnoreCase` for Linux ext4 filesystem compatibility.
- **HTTP Range Requests** — `enableRangeProcessing: true` on MKV streaming endpoint for browser seek/stream.
- **Seekable Playback** — Recordings page seek bar now restarts stream from estimated byte offset for actual seeking.

## Demo Screenshots

### Live View

![Live working](demo/LiveView.jpg)

### Recordings Page View

![NVR View](demo/recordings.jpg)

### Configuration

![Configuration](demo/ConfigPage.jpg)

### H96Max Linux Box with HDD

![Demo Camera](demo/H96MaxTVBox_HDD.jpg)

### RTSP Streaming on VLC Player

![RTSP Streaming to VLC Player ](demo/RTSP_On_VLC.jpg)

### CPU and Memory Usage(live using htop)

![Showing <10% load on CPU and 325MB memory](demo/Linux_htop.jpg)


## Tested Camera

- Camera Name     : `Maizic 3in1 WiFi CCTV Camera 3 Lens FS-15`
- Software version: `AppXMS_V1_V1.0.5.1_20250529`
- Firmware version: `Hw_HsXMQQFC_WF_QQ_20240805`

## Configuration Modes

The application supports three configuration modes, checked in this order:

### 1. CLI Mode (Command Line Arguments)

All four required arguments must be present to enter CLI mode:

```bash
./V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100
```

### 2. Config File Mode (config.json)

Run without arguments. The application looks for `config.json` in the executable folder:

```bash
./V380NVR-Recorder
```

If `config.json` exists, it loads the configuration and starts all services. The config file is auto-generated when you save settings via the web UI.

### 3. Web-Only Mode (Configuration Page)

Run without arguments and without `config.json`. The application starts only the web server and displays the configuration page:

```
http://localhost:8080
```

Fill in the camera details and click "Save & Restart". The config is written to `config.json` and the application restarts with all services enabled.

## Quick Start

### Web-Only Mode (Recommended for first-time setup)

```bash
./V380NVR-Recorder
```

- **Windows**: Opens `http://localhost:8080` (HTTP enabled by default)
- **Linux**: Opens `https://[SERVER_IP]:443` (HTTPS-only by default, self-signed cert)

Configure your camera and click "Save & Restart".

### Recordings Page

Access recorded videos at `http://localhost:8080/recordings`:

- **File list** with name, size, and date/time filters
- **Per-file controls**: Play/Pause (▶/⏸), seek bar with time display, download (📥), delete (🗑️) with confirmation
- **Playback in Tile 1** with synchronized video across 3 tiles (1920x1080 each from 1920x3240 H.265 source)
- **Audio controls**: Per-tile mute (🔊/🔇) + global mute all (🔊🔊/🔇🔇)
- **Fullscreen** (⤢) and download (📥) per tile
- **Delete API**: `DELETE /api/recordings/delete/{fileName}` with server-side file removal

### CLI Mode

Build and run:

```bash
dotnet build
dotnet run -- --id 95886601 --username admin --password password --ip 192.168.1.100
```

### Docker

Build the image:

```bash
docker build -t v380nvr-recorder .
```

Run the container (Linux - HTTPS on 443):

```bash
docker run --rm --name v380nvr-recorder -p 443:443 -p 8554:8554 v380nvr-recorder --id 95886601 --username admin --password password --ip 192.168.1.100
```

Run the container (Windows - HTTP on 8080, HTTPS on 8081):

```bash
docker run --rm --name v380nvr-recorder -p 8080:8080 -p 8081:8081 -p 8554:8554 v380nvr-recorder --id 95886601 --username admin --password password --ip 192.168.1.100
```

#### Main endpoints (Linux / HTTPS-only)

- RTSP: `rtsp://[SERVER_IP]:8554/live`
- Web UI (WebRTC 3-tile): `https://[SERVER_IP]:443`
- Recordings page: `https://[SERVER_IP]:443/recordings`
- go2rtc API: `https://[SERVER_IP]:443/go2rtc`
- go2rtc WebRTC: `:8555` (TCP/UDP)

#### Main endpoints (Windows / HTTP + HTTPS)

- RTSP: `rtsp://[SERVER_IP]:8554/live`
- Web UI (WebRTC 3-tile): `http://localhost:8080` or `https://localhost:8081`
- Recordings page: `http://localhost:8080/recordings` or `https://localhost:8081/recordings`
- go2rtc API: `http://localhost:1984`
- go2rtc WebRTC: `:8555` (TCP/UDP)

#### API endpoints

- `GET /api/recordings` — List recordings from configured storage location
- `GET /recordings/file/{fileName}` — Stream MKV file with range request support
- `DELETE /api/recordings/delete/{fileName}` — Delete recording file

## Live Video Recording

The application can record live H.265 RTSP streams to `.mkv` files using ffmpeg with zero transcoding.

### Features

- **Zero transcoding**: H.265 video and G.711 audio streams are copied directly (`-c copy`)
- **10-second pre-roll**: Named pipe kernel buffer provides ~10s of pre-recorded footage in each segment
- **3-minute segments**: Automatic segment rotation every 180 seconds
- **In-memory buffering**: All pre-roll buffering happens in OS kernel memory — no temporary disk writes
- **Timestamped files**: Recordings named `recording_YYMMDD-HHMMSS_0001.mkv`

### Configuration

Add to `config.json`:

```json
{
  "camera": {
    "id": "12345678",
    "ip": "[SERVER_IP]",
    "port": 8800,
    "username": "camera_user",
    "password": "camera_password",
    "source": "lan",
    "quality": "hd"
  },
  "stream": {
    "rtspPort": 8554,
    "httpPort": 8080,
    "httpsPort": 443,
    "enableHttp": false,
    "debugLogging": false
  },
  "nvr": {
    "storageLocation": "D:\\Recordings",
    "enableRecording": true
  }
}
```

**Linux defaults** (auto-applied if not in config): `httpsPort: 443`, `enableHttp: false`
**Windows defaults**: `httpPort: 8080`, `httpsPort: 8081`, `enableHttp: true`

### Controls on main page

- Click **Record** button on the live view page to start/stop recording
- Recording status shown in the service status panel (top-right and controls panel)
- Files saved to configured `storageLocation` directory

### Recordings Page (`/recordings`)

- **Browse & filter** recordings by date, time, or search text
- **Play recordings** directly in browser using WebCodecs H.265 decoder (Chrome 94+, Edge 94+)
- **Per-file playback controls**: Play/Pause, seek bar with elapsed time, download, delete
- **Delete with confirmation** — removes file from storage and refreshes list
- **3-tile synchronized playback** — same 1920x1080 tile layout as live view
- **Per-tile audio mute** + global mute all tiles
- **Fullscreen** per tile for detailed review
- **Download tile capture** as WebM (5-second capture)

### Requirements
- **go2rtc binaries** must be downloaded and placed in the `tools` directory for    
  - use with the application. The project source is available at https://github.com/AlexxIT/go2rtc.
- **ffmpeg** must be installed and available in system PATH
  - Linux (Docker): Automatically installed via `apt-get` in Dockerfile
  - Windows: Download from https://ffmpeg.org/download.html and add to PATH
  - Verify: `ffmpeg -version`

### Architecture

```
┌─────────────┐     H.265 + ALAW      ┌──────────────────┐
│ H.265 + ALAW │ ─────────────────────▶ │  V380Client      │
└─────────────┘                       │  (decrypt, parse) │
                                        └────────┬─────────┘
                                                 │
          ┌──────────────────────────────────────┼──────────────────────────────────────┐
          ▼                                      ▼                                      ▼
┌───────────────┐                      ┌───────────────┐                      ┌───────────────┐
│ MKV Recorder  │                      │ RTSP Server   │                      │ WebSocket     │
│ (disk)        │                      │ (H.265 passthru)│                     │ Server        │
└───────┬───────┘                      └───────┬───────┘                      └───────┬───────┘
        │                                      │                                      │
        ▼                                      ▼                                      ▼
┌───────────────┐                      ┌───────────────┐                      ┌───────────────┐
│ MKV segments  │                      │ RTSP clients  │                      │ Browser       │
│ (disk)        │                      │ (VLC, go2rtc) │                      │ (WebCodecs)   │
└───────────────┘                      └───────────────┘                      └───────┬───────┘
                                                                                        │
                                                ┌───────────────────────────────────────┐
                                                ▼
                                         ┌───────────────┐
                                         │ Opus Encoder  │  (single shared ffmpeg)
                                         │ (PCMA→Opus)   │
                                         └───────────────┘
                                                │
                                                ▼
                                         ┌───────────────┐
                                         │ HLS Fallback  │  (optional, Safari only)
                                         │ H.265→H.264   │  (HLS segments in RAM)
                                         └───────────────┘
```

## Configuration Modes

The application supports three configuration modes, checked in this order:

### 1. CLI Mode (Command Line Arguments)

All four required arguments must be present to enter CLI mode:

```bash
./V380NVR-Recorder --id 12345678 --username admin --password secret --ip 192.168.1.100
```

### 2. Config File Mode (config.json)

Run without arguments. The application looks for `config.json` in the executable folder:

```bash
./V380NVR-Recorder
```

If `config.json` exists, it loads the configuration and starts all services. The config file is auto-generated when you save settings via the web UI.

### 3. Web-Only Mode (Configuration Page)

Run without arguments and without `config.json`. The application starts only the web server and displays the configuration page:

```
http://localhost:8080
```

Fill in the camera details and click "Save & Restart". The config is written to `config.json` and the application restarts with all services enabled.

## Command Line Arguments

| Argument | Default | Required | Description |
|----------|---------|----------|-------------|
| `--id` | - | Yes* | Camera device ID (*required for CLI mode) |
| `--username` | `admin` | Yes* | Camera username (*required for CLI mode) |
| `--password` | - | Yes* | Camera password (*required for CLI mode) |
| `--ip` | - | Yes* | Camera IP address (*required for CLI mode, LAN only) |
| `--port` | `8800` | No | Camera port |
| `--source` | `lan` | No | `lan` or `cloud` |
| `--output` | `rtsp` | No | `video`, `audio`, or `rtsp` |
| `--quality` | `hd` | No | Stream quality: `sd` or `hd` |
| `--rtsp-port` | `8554` | No | RTSP server port |
| `--http-port` | `8080` | No | HTTP server port (Windows default) |
| `--https-port` | `8081` / `443` | No | HTTPS server port (8081 Windows, 443 Linux) |
| `--no-http` | `false` | No | Disable HTTP, enable HTTPS-only mode |
| `--discover` | `false` | No | Discover compatible devices on LAN |
| `--debug` | `false` | No | Enable verbose debug logging |
| `--no-video` | `false` | No | Audio-only RTSP (skip video output) |
| `--help` | `false` | No | Show help |

## Usage Examples

### Web-Only Mode (Configuration Page)

Run without arguments to start the configuration page:

```bash
./V380NVR-Recorder
```

Open `http://localhost:8080` in your browser, fill in camera details, and save.

### Discover devices

```bash
./V380NVR-Recorder --discover
```

### Video to stdout

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2 --output video | ffplay -f h264 -i pipe:0
```

### Audio to stdout

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2 --output audio | ffplay -f alaw -ar 8000 -ac 1 -i pipe:0
```

### RTSP streaming

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2
```

### Cloud relay mode

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --source cloud
```

### Audio-only RTSP

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2 --no-video
```

### Lower-load SD mode

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2 --quality sd
```

### Debug mode

```bash
./V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2 --debug
```

## Build From Source

```bash
git clone https://github.com/PyanSofyan/V380Decoder.git
cd V380NVR-Recorder
dotnet build
dotnet run -- --id 12345678 --username admin --password password --ip 192.168.1.2
```

## Publish

```bash
dotnet publish -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./publish/linux-x64
dotnet publish -c Release -r linux-arm64 --self-contained true -p:PublishSingleFile=true -o ./publish/linux-arm64
dotnet publish -c Release -r linux-arm --self-contained true -p:PublishSingleFile=true -o ./publish/linux-arm
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./publish/win-x64
dotnet publish -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -o ./publish/win-x86
```

## Run As A Service

Example `systemd` unit:

```ini
[Unit]
Description=V380 Camera Decoder
After=network.target

[Service]
Type=simple
User=YOUR_USERNAME
WorkingDirectory=/home/YOUR_USERNAME/v380nvr-recorder
ExecStart=/home/YOUR_USERNAME/v380nvr-recorder/V380NVR-Recorder --id 12345678 --username admin --password password --ip 192.168.1.2
Restart=always
RestartSec=5

[Install]
WantedBy=multi.target
```

## Linux Deployment with HTTPS (Port 443, HTTPS-Only)

### Default Behavior on Linux

On Linux, the application **automatically defaults to HTTPS-only on port 443** (HTTP disabled). No additional configuration needed — just run the app.

### 1. Generate Self-Signed Certificate (Production)

```bash
# Generate private key and self-signed certificate with SANs
openssl req -x509 -newkey rsa:2048 -nodes -keyout nvr.key -out nvr.crt -days 3650 \
  -subj "/CN=V380NVR-Recorder" \
  -addext "subjectAltName=DNS:localhost,IP:127.0.0.1,IP:::1,IP:192.168.1.15"

# Convert to PFX (PKCS#12) for Kestrel
openssl pkcs12 -export -out nvr.pfx -inkey nvr.key -in nvr.crt -password pass:your-secure-password

# Copy to deployment directory
mkdir -p /home/NVRRecorder/publish
cp nvr.pfx /home/NVRRecorder/publish/
```

### 2. appsettings.json for /home/NVRRecorder/publish/ (Optional)

If using a PFX certificate, configure it. Otherwise, a self-signed cert is auto-generated.

```json
{
  "Https": {
    "CertPath": "/home/NVRRecorder/publish/nvr.pfx",
    "CertPassword": "your-secure-password",
    "Port": 443
  },
  "Stream": {
    "HttpsPort": 443,
    "EnableHttp": false
  }
}
```

### 3. systemd Service File (/etc/systemd/system/v380nvr.service)

```ini
[Unit]
Description=V380NVR-Recorder
After=network.target

[Service]
Type=simple
User=nvr
WorkingDirectory=/home/NVRRecorder/publish
ExecStart=/home/NVRRecorder/publish/V380NVR-Recorder
Restart=always
RestartSec=5
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=HTTPS__CERTPATH=/home/NVRRecorder/publish/nvr.pfx
Environment=HTTPS__CERTPASSWORD=your-secure-password
Environment=HTTPS__PORT=443
Environment=STREAM__ENABLEHTTP=false
Environment=STREAM__HTTPSPORT=443

[Install]
WantedBy=multi-user.target
```

### 4. Deploy and Start

```bash
# Publish for linux-arm64 (run on build machine)
dotnet publish -c Release -r linux-arm64 --self-contained true -o /home/NVRRecorder/publish

# On target device
sudo systemctl daemon-reload
sudo systemctl enable v380nvr
sudo systemctl start v380nvr
sudo systemctl status v380nvr
```

### 5. Access (Linux Default)

- **HTTPS**: `https://192.168.1.15:443` (HTTPS-only, WebCodecs works — click Advanced → Proceed for self-signed cert)
- **HTTP**: Disabled by default. Enable with `STREAM__ENABLEHTTP=true` or `--no-http false` if needed.

### 6. Configure via Web UI

1. Open `https://192.168.1.15:443` → click "Advanced" → "Proceed"
2. Go to configuration page, enter camera credentials
3. HTTPS settings persist to `config.json` automatically

## Acknowledgements

| Source | Contribution |
|---|---|
 [sekoudrame-sketch](https://github.com/felipemarques/camera-v380decoder/pull/11) | PR #11 for Direct H265 Streaming without transcoding.
| [Vasang123](https://github.com/felipemarques/camera-v380decoder/pull/5) | PR #5 for fixing the audio issue
| [felipemarques/camera-v380decoder](https://github.com/felipemarques/camera-v380decoder) | The repo this project is maintained as/cloned from |
| [PyanSofyan/V380Decoder](https://github.com/PyanSofyan/V380Decoder) | The C#/.NET codebase this fork descends from, extended for newer/3-lens H.265 cameras |
| [prsyahmi/v380](https://github.com/prsyahmi/v380) | Original V380 protocol reverse engineering (video/H.264 extraction) |
| [jericjan/v380-audio-player](https://github.com/jericjan/v380-audio-player) | Reference used to identify the real V380 audio codec (IMA-ADPCM, not G.711 A-law) |
| [acida/pyima](https://github.com/acida/pyima) | Original IMA-ADPCM encoder/decoder that the audio fix is ported from |
| [Cyberlink Security](https://cyberlinksecurity.ie/vulnerabilities-to-exploit-a-chinese-ip-camera/) | Protocol and vulnerability research around V380 devices |
| Wireshark, PacketSender, JADX, Ghidra, Frida | Tooling used in the broader reverse engineering workflow |