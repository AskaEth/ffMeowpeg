using System.Text.Json;
using System.Text.Json.Serialization;

namespace FfMeowpeg.App.Services;

public interface ISettingsService
{
    AppSettings Current { get; }

    string SettingsFilePath { get; }

    /// <summary>Raised after <see cref="Save"/> persisted the current values.</summary>
    event EventHandler? Changed;

    void Save();
}

public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object gate = new();

    public SettingsService()
    {
        SettingsFilePath = Path.Combine(ConfigPaths.ResolveConfigDirectory(), "settings.json");
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public string SettingsFilePath { get; }

    public event EventHandler? Changed;

    public void Save()
    {
        lock (gate)
        {
            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporaryPath = SettingsFilePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(temporaryPath, SettingsFilePath, overwrite: true);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return loaded is null ? new AppSettings() : Sanitize(loaded);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    private static AppSettings Sanitize(AppSettings settings)
    {
        settings.Concurrency = Math.Clamp(settings.Concurrency, 1, 16);
        settings.OutputDirectory ??= string.Empty;
        settings.FfmpegPath ??= string.Empty;
        settings.Language = string.IsNullOrWhiteSpace(settings.Language) ? "zh-CN" : settings.Language;
        return settings;
    }
}

internal static class ConfigPaths
{
    private const string PortableFolderName = "config";
    private const string AppFolderName = "ffMeowpeg";

    public static string ResolveConfigDirectory()
    {
        var portableDirectory = Path.Combine(AppContext.BaseDirectory, PortableFolderName);
        if (IsWritable(portableDirectory))
        {
            return portableDirectory;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, AppFolderName, PortableFolderName);
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probePath = Path.Combine(directory, ".write-probe");
            File.WriteAllText(probePath, string.Empty);
            File.Delete(probePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
