using System.Security.Cryptography;
using System.Text.Json;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Infrastructure;

public sealed class WindowsFileSystem : IFileSystem
{
    private const int DefaultBufferSize = 1024 * 1024; // 1 MB

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool IsReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & FileAttributes.ReparsePoint) != 0;
    }

    public FileSnapshot GetFileSnapshot(string path)
    {
        var info = new FileInfo(path);
        return new FileSnapshot(info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public IEnumerable<string> EnumerateFiles(string directoryPath) =>
        Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly);

    public IEnumerable<string> EnumerateDirectories(string directoryPath) =>
        Directory.EnumerateDirectories(directoryPath, "*", SearchOption.TopDirectoryOnly);

    public void CreateDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, DefaultBufferSize, useAsync: true);

    public Stream OpenWriteNew(string path) =>
        new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, DefaultBufferSize, useAsync: true);

    public void MoveAtomic(string sourcePath, string destinationPath, bool overwrite = false) =>
        File.Move(sourcePath, destinationPath, overwrite);

    public void SetLastWriteTimeUtc(string path, DateTimeOffset lastWriteUtc) =>
        File.SetLastWriteTimeUtc(path, lastWriteUtc.UtcDateTime);
}

public sealed class StreamingSha256Provider : IHashProvider
{
    private const int DefaultBufferSize = 1024 * 1024; // 1 MB

    public async Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hashBytes);
    }

    public async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            DefaultBufferSize,
            useAsync: true);

        return await ComputeSha256Async(stream, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class WindowsStorageInspector : IStorageInspector
{
    public bool IsDestinationAvailable(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return false;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(destinationPath));
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady && Directory.Exists(root);
        }
        catch
        {
            return false;
        }
    }

    public DestinationHealth InspectDestination(string destinationPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(destinationPath);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return new DestinationHealth(false, false, null, null, null, "Could not determine drive root.");
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return new DestinationHealth(false, false, null, null, null, $"Drive '{root}' is not ready.");
            }

            var writable = ProbeDirectoryWritable(fullPath);
            return new DestinationHealth(
                IsAccessible: true,
                IsWritable: writable,
                FreeBytes: drive.AvailableFreeSpace,
                TotalBytes: drive.TotalSize,
                FileSystemFormat: drive.DriveFormat,
                Error: writable ? null : "Destination directory is not writable.");
        }
        catch (Exception ex)
        {
            return new DestinationHealth(false, false, null, null, null, ex.Message);
        }
    }

    private static bool ProbeDirectoryWritable(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            var probeFile = Path.Combine(directoryPath, $".nepi_write_probe_{Guid.NewGuid():N}.tmp");
            using (File.Create(probeFile, 1, FileOptions.DeleteOnClose))
            {
                // Created and deleted on close to verify write permission without leaving artifacts.
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class JsonBackupProgressStore : IBackupProgressStore
{
    public const string ManifestFileName = "manifest.json";
    public const string TempManifestFileName = "manifest.tmp.json";

    public async Task SaveProgressAsync(
        string backupRootPath,
        BackupManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRootPath);
        ArgumentNullException.ThrowIfNull(manifest);

        Directory.CreateDirectory(backupRootPath);
        var tempPath = Path.Combine(backupRootPath, TempManifestFileName);
        var finalPath = Path.Combine(backupRootPath, ManifestFileName);

        var json = BackupManifestSerializer.Serialize(manifest);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, finalPath, overwrite: true);
    }

    public async Task<BackupManifest?> LoadProgressAsync(
        string backupRootPath,
        CancellationToken cancellationToken = default)
    {
        var finalPath = Path.Combine(backupRootPath, ManifestFileName);
        if (!File.Exists(finalPath))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(finalPath, cancellationToken).ConfigureAwait(false);
        return BackupManifestSerializer.Deserialize(json);
    }
}

public sealed class JsonBackupHistoryStore : IBackupHistoryStore
{
    private readonly string _historyFilePath;

    public JsonBackupHistoryStore(string historyFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyFilePath);
        _historyFilePath = historyFilePath;
    }

    public async Task AppendAsync(BackupHistoryRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var records = (await LoadAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
        records.Add(record);

        var directory = Path.GetDirectoryName(_historyFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _historyFilePath + ".tmp";
        var json = JsonSerializer.Serialize(records, BackupManifestSerializer.DefaultOptions);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _historyFilePath, overwrite: true);
    }

    public async Task<IReadOnlyList<BackupHistoryRecord>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_historyFilePath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(_historyFilePath, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<BackupHistoryRecord>>(json, BackupManifestSerializer.DefaultOptions) ?? [];
    }
}
