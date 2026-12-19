using System.IO;
using System.Text.Json;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Security;
using NepiBackupGuardian.Infrastructure;

namespace NepiBackupGuardian.App.Services;

public sealed class AppSettings
{
    public List<string> DefaultScanRoots { get; set; } = [];
    public bool IncludeRemovableDrives { get; set; } = true;
    public bool IncludeMachineMetadata { get; set; } = false;
    public int BufferSizeBytes { get; set; } = 1024 * 1024;
    public long SafetyMarginBytes { get; set; } = SpaceGuard.DefaultSafetyMarginBytes;
    public int ProgressPersistIntervalFiles { get; set; } = 25;
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string SettingsFilePath { get; }

    public AppSettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NepiBackupGuardian",
                "settings.json")
            : settingsFilePath;
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = SettingsFilePath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }
}

public interface IDialogService
{
    string? PickFolder(string title, string? initialDirectory = null);
}

public sealed class WpfDialogService : IDialogService
{
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}

public sealed class AppServices
{
    public string AppDataDirectory { get; }
    public string HistoryCatalogPath { get; }
    public string RestoreReportsRoot { get; }

    public AppSettingsStore SettingsStore { get; }
    public AppSettings Settings { get; set; }

    public Core.Abstractions.IFileSystem FileSystem { get; }
    public StreamingSha256Provider HashProvider { get; }
    public WindowsStorageInspector StorageInspector { get; }
    public JsonBackupProgressStore BackupProgressStore { get; }
    public JsonRestoreProgressStore RestoreProgressStore { get; }
    public JsonBackupCatalogStore BackupCatalogStore { get; }
    public WindowsRemovableDriveProvider RemovableDriveProvider { get; }
    public WindowsVolumeIdentityProvider VolumeIdentityProvider { get; }
    public WindowsPersonalFolderDiscovery FolderDiscovery { get; }
    public BackupEngine BackupEngine { get; }
    public RestoreEngine RestoreEngine { get; }
    public BackupSessionDiscoveryService DiscoveryService { get; }
    public IDialogService DialogService { get; }

    public AppServices() : this(new WindowsFileSystem(), null)
    {
    }

    public AppServices(Core.Abstractions.IFileSystem fileSystem, string? appDataDirectoryOverride = null)
    {
        AppDataDirectory = string.IsNullOrWhiteSpace(appDataDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NepiBackupGuardian")
            : appDataDirectoryOverride;
        HistoryCatalogPath = Path.Combine(AppDataDirectory, "backup-catalog.json");
        RestoreReportsRoot = Path.Combine(AppDataDirectory, "restore-reports");

        SettingsStore = new AppSettingsStore(Path.Combine(AppDataDirectory, "settings.json"));
        Settings = SettingsStore.Load();

        FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        HashProvider = new StreamingSha256Provider();
        StorageInspector = new WindowsStorageInspector();
        BackupProgressStore = new JsonBackupProgressStore();
        RestoreProgressStore = new JsonRestoreProgressStore();
        BackupCatalogStore = new JsonBackupCatalogStore(HistoryCatalogPath);
        RemovableDriveProvider = new WindowsRemovableDriveProvider();
        VolumeIdentityProvider = new WindowsVolumeIdentityProvider();
        FolderDiscovery = new WindowsPersonalFolderDiscovery();

        BackupEngine = new BackupEngine(FileSystem, HashProvider, StorageInspector, BackupProgressStore);
        RestoreEngine = new RestoreEngine(FileSystem, HashProvider, StorageInspector, BackupProgressStore, RestoreProgressStore);
        DiscoveryService = new BackupSessionDiscoveryService(FileSystem, StorageInspector, RemovableDriveProvider, BackupCatalogStore, VolumeIdentityProvider);
        DialogService = new WpfDialogService();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "—";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes:N0} B" : $"{value:0.##} {units[index]}";
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m {duration.Seconds}s";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}m {duration.Seconds}s";
        }

        return $"{Math.Max(0, duration.Seconds)}s";
    }

    public static string FriendlyStateLabel(DiscoveredBackupState state) => state switch
    {
        DiscoveredBackupState.ValidCompleted => "Completed",
        DiscoveredBackupState.ValidCompletedWithErrors => "With errors",
        DiscoveredBackupState.ValidIncomplete => "Incomplete",
        DiscoveredBackupState.ValidCancelled => "Cancelled",
        DiscoveredBackupState.ValidDisconnected => "Disconnected",
        DiscoveredBackupState.CorruptedManifest => "Corrupted",
        DiscoveredBackupState.UnsupportedSchema => "Unsupported schema",
        DiscoveredBackupState.Unavailable => "Unavailable",
        _ => state.ToString()
    };
}
