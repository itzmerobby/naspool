using System.Text.Json;

namespace NasPool.Core;

public sealed class Config
{
    public string DatabasePath { get; set; } = "naspool.db";
    public string Listen { get; set; } = "http://0.0.0.0:8080";
    public string Username { get; set; } = "nas";
    public string Password { get; set; } = "";
    /// <summary>Free space always left untouched on each device.</summary>
    public long ReserveMB { get; set; } = 1024;
    public int BackupMinutes { get; set; } = 5;
    /// <summary>A file of at least this size is "large".</summary>
    public long LargeFileMB { get; set; } = 1024;
    /// <summary>A device of at least this capacity (decimal GB, as printed on the box) is "large".</summary>
    public long LargeDeviceGB { get; set; } = 128;
    /// <summary>If no device of the right class can take a file, use the other class instead of refusing.</summary>
    public bool AllowSpillover { get; set; }
    /// <summary>Minimum log level: Trace, Debug, Information, Warning, Error or Critical.</summary>
    public string LogLevel { get; set; } = "Information";

    public bool IsLargeFile(long size) => size >= LargeFileMB * 1024 * 1024;

    public static Config Load(string file)
    {
        var full = Path.GetFullPath(file);
        var cfg = File.Exists(full)
            ? JsonSerializer.Deserialize(File.ReadAllText(full), ConfigJsonContext.Default.Config)!
            : new Config();

        // Relative DB paths are relative to the config file, not the current directory.
        cfg.DatabasePath = Path.GetFullPath(cfg.DatabasePath, Path.GetDirectoryName(full)!);
        cfg.Password = Environment.GetEnvironmentVariable("NASPOOL_PASSWORD") ?? cfg.Password;
        cfg.LogLevel = Environment.GetEnvironmentVariable("NASPOOL_LOGLEVEL") ?? cfg.LogLevel;
        return cfg;
    }
}
