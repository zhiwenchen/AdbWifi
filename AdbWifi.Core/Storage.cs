using System.Text.Json;

namespace AdbWifi.Core;

public sealed class Settings
{
    public string AdbPath { get; set; } = "";
    public string ScrcpyPath { get; set; } = "";
    public Profile? Profile { get; set; }
    public bool AutoReconnect { get; set; } = true;
    public bool ReconnectPaused { get; set; }
    public bool LightTheme { get; set; }
    public string? ThemeMode { get; set; }
    public string Material { get; set; } = "Acrylic";
    public string Tint { get; set; } = "Balanced";
    public string Accent { get; set; } = "Blue";
    public bool Animations { get; set; } = true;
    public int FixedPort { get; set; } = 5555;
    public List<string> RemovedEndpoints { get; set; } = [];
}

public sealed class Storage
{
    public string DirectoryPath { get; }
    public string LogPath => Path.Combine(DirectoryPath, "AdbWifi.log");
    public event Action<string>? Logged;
    private readonly object sync = new();

    public Storage(string? path = null)
    {
        DirectoryPath = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdbWifi");
        Directory.CreateDirectory(DirectoryPath);
    }

    public Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(DirectoryPath, "settings.json"))) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log("首次启动或配置不可读：" + e.Message); return new() { ThemeMode = "System" }; }
    }

    public void Save(Settings settings)
    {
        lock (sync)
        {
            string path = Path.Combine(DirectoryPath, "settings.json");
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
    }

    public void Log(string message)
    {
        string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {message}";
        lock (sync)
        {
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 2 * 1024 * 1024) File.Move(LogPath, LogPath + ".1", true);
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Logging must not interrupt recovery. */ }
        }
        Logged?.Invoke(line);
    }
}
