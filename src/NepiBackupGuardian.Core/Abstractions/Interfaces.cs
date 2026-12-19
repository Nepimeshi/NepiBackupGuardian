using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Abstractions;

public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    bool IsReparsePoint(string path);
    FileSnapshot GetFileSnapshot(string path);
    IEnumerable<string> EnumerateFiles(string directoryPath);
    IEnumerable<string> EnumerateDirectories(string directoryPath);
    void CreateDirectory(string directoryPath);
    Stream OpenRead(string path);
    Stream OpenWriteNew(string path);
    void MoveAtomic(string sourcePath, string destinationPath, bool overwrite = false);
    void SetLastWriteTimeUtc(string path, DateTimeOffset lastWriteUtc);
}

public interface IHashProvider
{
    Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken = default);
    Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default);
}

public interface IStorageInspector
{
    DestinationHealth InspectDestination(string destinationPath);
    bool IsDestinationAvailable(string destinationPath);
}

public interface IBackupProgressStore
{
    Task SaveProgressAsync(string backupRootPath, Manifest.BackupManifest manifest, CancellationToken cancellationToken = default);
    Task<Manifest.BackupManifest?> LoadProgressAsync(string backupRootPath, CancellationToken cancellationToken = default);
}

public interface IBackupHistoryStore
{
    Task AppendAsync(BackupHistoryRecord record, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BackupHistoryRecord>> LoadAllAsync(CancellationToken cancellationToken = default);
}

public sealed record VolumeIdentity(
    string? VolumeGuidPath,
    string? VolumeSerialNumber,
    string? FileSystemFormat)
{
    public bool HasStrongIdentity =>
        !string.IsNullOrWhiteSpace(VolumeGuidPath) || !string.IsNullOrWhiteSpace(VolumeSerialNumber);
}

public enum VolumeMatchResult
{
    ReliableMatch,
    DifferentVolume,
    Ambiguous
}

public interface IVolumeIdentityProvider
{
    VolumeIdentity GetVolumeIdentity(string path);
}

public static class VolumeIdentityMatcher
{
    public static VolumeMatchResult Compare(VolumeIdentity? a, VolumeIdentity? b)
    {
        if (a is null || b is null)
        {
            return VolumeMatchResult.Ambiguous;
        }

        var hasGuidA = !string.IsNullOrWhiteSpace(a.VolumeGuidPath);
        var hasGuidB = !string.IsNullOrWhiteSpace(b.VolumeGuidPath);

        if (hasGuidA && hasGuidB)
        {
            return string.Equals(
                NormalizeGuidPath(a.VolumeGuidPath!),
                NormalizeGuidPath(b.VolumeGuidPath!),
                StringComparison.OrdinalIgnoreCase)
                ? VolumeMatchResult.ReliableMatch
                : VolumeMatchResult.DifferentVolume;
        }

        var hasSerialA = !string.IsNullOrWhiteSpace(a.VolumeSerialNumber);
        var hasSerialB = !string.IsNullOrWhiteSpace(b.VolumeSerialNumber);

        if (hasSerialA && hasSerialB)
        {
            return string.Equals(
                a.VolumeSerialNumber!.Trim(),
                b.VolumeSerialNumber!.Trim(),
                StringComparison.OrdinalIgnoreCase)
                ? VolumeMatchResult.ReliableMatch
                : VolumeMatchResult.DifferentVolume;
        }

        return VolumeMatchResult.Ambiguous;
    }

    private static string NormalizeGuidPath(string guidPath) =>
        guidPath.Trim().TrimEnd('\\', '/');
}
