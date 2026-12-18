namespace V380NVRRecorder.src
{
    public class CameraConfig
    {
        public int id { get; set; }
        public string ip { get; set; } = "";
        public int port { get; set; } = 8800;
        public string username { get; set; } = "admin";
        public string password { get; set; } = "";
        public string source { get; set; } = "lan";
        public string quality { get; set; } = "hd";
    }

    public class StreamConfig
    {
        public int rtspPort { get; set; } = 8554;
        public int httpPort { get; set; } = 8080;
        public int httpsPort { get; set; } = 443;
        public bool enableHttp { get; set; } = true;
        public bool debugLogging { get; set; }
    }

    public class HttpsConfig
    {
        public string certPath { get; set; } = "";
        public string certPassword { get; set; } = "";
        public int port { get; set; } = 8081;
    }

    public class NvrConfig
    {
        public bool enableRecording { get; set; } = false;
        public int retentionDays { get; set; } = 7;
        public string storageLocation { get; set; } = "";
        public double minDiskSpaceGb { get; set; } = 10;
    }

    public class AppConfig
    {
        public CameraConfig camera { get; set; } = new();
        public StreamConfig stream { get; set; } = new();
        public HttpsConfig https { get; set; } = new();
        public NvrConfig nvr { get; set; } = new();
    }
}
