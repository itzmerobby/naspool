using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pantheon;

namespace NasPool.Core;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(Config))]
public sealed partial class ConfigJsonContext : JsonSerializerContext;

[JsonSerializable(typeof(Marker))]
public sealed partial class MarkerJsonContext : JsonSerializerContext;

public sealed class Config
{
    public string DatabasePath { get; set; } = "naspool.db";
    /// <summary>Extra places to look for devices. A trailing "/*" means every subfolder.</summary>
    public List<string> ScanPaths { get; set; } = [];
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

/// <summary>Provides the loaded configuration to every module in either host.</summary>
public sealed class ConfigModule(Config config) : IModule<IApplication, IApplicationBuilder<IApplication>>
{
    public Type[] Dependencies => [];

    public void ConfigureBuilder(IApplicationBuilder<IApplication> builder) =>
        builder.Services.AddSingleton(config);

    public void ConfigureApplication(IApplication app) =>
        app.Services.GetRequiredService<ILogger<ConfigModule>>().LogInformation(
            "naspool {Host} starting: db={DbPath}, listen={Listen}, user={Username}, largeFile>={LargeFileMB}MB, largeDevice>={LargeDeviceGB}GB, spillover={AllowSpillover}, backupEvery={BackupMinutes}m, log={LogLevel}",
            app.GetType().Name, config.DatabasePath, config.Listen, config.Username,
            config.LargeFileMB, config.LargeDeviceGB, config.AllowSpillover, config.BackupMinutes, config.LogLevel);
}
