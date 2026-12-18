using System.Text.Json;
using System.Text.Json.Serialization;

namespace V380NVRRecorder.src
{
    public class ConfigManager
    {
        private readonly string _configPath;
        private readonly object _lock = new();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        public AppConfig Config { get; private set; } = new();
        public bool HasConfig { get; private set; }

        public ConfigManager()
        {
            _configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
            LoadConfig();
        }

        public ConfigManager(string customPath)
        {
            _configPath = customPath;
            LoadConfig();
        }

        private void LoadConfig()
        {
            if (File.Exists(_configPath))
            {
                try
                {
                    var json = File.ReadAllText(_configPath);
                    Config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
                    HasConfig = true;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CONFIG] Failed to load {_configPath}: {ex.Message}");
                    Config = new AppConfig();
                    HasConfig = false;
                }
            }
            else
            {
                HasConfig = false;
            }
        }

        public bool SaveConfig(AppConfig newConfig)
        {
            lock (_lock)
            {
                try
                {
                    var json = JsonSerializer.Serialize(newConfig, JsonOptions);
                    var tempPath = _configPath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, _configPath, true);
                    Config = newConfig;
                    HasConfig = true;
                    return true;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CONFIG] Failed to save {_configPath}: {ex.Message}");
                    return false;
                }
            }
        }

        public string GetConfigPath() => _configPath;

        public bool IsConfigured()
        {
            if (!HasConfig) return false;
            var cam = Config.camera;
            if (cam.id == 0) return false;
            if (string.IsNullOrEmpty(cam.password)) return false;
            if (string.IsNullOrEmpty(cam.ip) && cam.source != "cloud") return false;
            return true;
        }
    }
}
