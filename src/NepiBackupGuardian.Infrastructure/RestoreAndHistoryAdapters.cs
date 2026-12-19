using System.Text.Json;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;

namespace NepiBackupGuardian.Infrastructure;

public sealed class JsonRestoreProgressStore : IRestoreProgressStore
{
    public const string ReportFileName = "restore-report.json";
    public const string TempReportFileName = "restore-report.tmp.json";

    public async Task SaveReportAsync(
        string reportDirectory,
        RestoreSessionReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportDirectory);
        ArgumentNullException.ThrowIfNull(report);

        Directory.CreateDirectory(reportDirectory);
        var tempPath = Path.Combine(reportDirectory, TempReportFileName);
        var finalPath = Path.Combine(reportDirectory, ReportFileName);

        var json = JsonSerializer.Serialize(report, BackupManifestSerializer.DefaultOptions);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, finalPath, overwrite: true);
    }

    public async Task<RestoreSessionReport?> LoadReportAsync(
        string reportDirectory,
        CancellationToken cancellationToken = default)
    {
        var finalPath = Path.Combine(reportDirectory, ReportFileName);
        if (!File.Exists(finalPath))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(finalPath, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<RestoreSessionReport>(json, BackupManifestSerializer.DefaultOptions);
    }
}

public sealed class JsonBackupCatalogStore : IBackupCatalogStore
{
    private readonly string _catalogFilePath;

    public JsonBackupCatalogStore(string catalogFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogFilePath);
        _catalogFilePath = catalogFilePath;
    }

    public async Task SaveCatalogAsync(
        IReadOnlyList<DiscoveredBackupSession> sessions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var dir = Path.GetDirectoryName(_catalogFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _catalogFilePath + ".tmp";
        var json = JsonSerializer.Serialize(sessions, BackupManifestSerializer.DefaultOptions);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _catalogFilePath, overwrite: true);
    }

    public async Task<IReadOnlyList<DiscoveredBackupSession>> LoadCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_catalogFilePath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(_catalogFilePath, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<DiscoveredBackupSession>>(json, BackupManifestSerializer.DefaultOptions) ?? [];
    }
}

public sealed class WindowsRemovableDriveProvider : IRemovableDriveProvider
{
    public IReadOnlyList<string> GetReadyRemovableDriveRoots()
    {
        var roots = new List<string>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Removable && drive.IsReady)
                    {
                        roots.Add(drive.RootDirectory.FullName);
                    }
                }
                catch
                {
                    // Skip unreadable/unready drives safely.
                }
            }
        }
        catch
        {
            // Return whatever drives were safely inspected.
        }

        return roots;
    }
}
