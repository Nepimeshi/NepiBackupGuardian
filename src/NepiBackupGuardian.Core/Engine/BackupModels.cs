using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Engine;

public sealed record DiscoveredFolder(
    string DisplayName,
    string Path,
    bool Exists,
    bool IsCustom = false);

public sealed record ScannedFile(
    string SourceRootId,
    string FullPath,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteUtc);

public sealed record BackupScanProgress(
    string CurrentPath,
    long FilesDiscovered,
    long TotalBytes,
    long SkippedCount,
    long InaccessibleCount);

public sealed record BackupPreview(
    IReadOnlyList<SourceRootEntry> SourceRoots,
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<SkippedEntry> SkippedEntries,
    IReadOnlyList<Security.SourceOverlapGuard.OverlapPair> Overlaps,
    long TotalFiles,
    long TotalBytes,
    long LargestFileBytes,
    long InaccessibleCount);

public sealed record BackupRequest(
    IReadOnlyList<string> SourcePaths,
    string DestinationParentPath,
    string? CustomBackupFolderName = null,
    bool IncludeMachineMetadata = false,
    string AppVersion = "0.2.0",
    int ProgressPersistIntervalFiles = 25,
    int BufferSizeBytes = 1024 * 1024,
    long SafetyMarginBytes = Security.SpaceGuard.DefaultSafetyMarginBytes,
    IReadOnlyCollection<string>? ExcludedFilePaths = null);

public enum BackupPhase
{
    Validating,
    Scanning,
    Copying,
    Verifying,
    Finalizing,
    Completed
}

public sealed record BackupProgressReport(
    BackupPhase Phase,
    string? CurrentFile,
    long ProcessedFiles,
    long TotalFiles,
    long ProcessedBytes,
    long TotalBytes,
    long FailedFiles);

public sealed record BackupExecutionResult(
    BackupManifest Manifest,
    string BackupRootPath,
    string ManifestPath);

public interface IPersonalFolderDiscovery
{
    IReadOnlyList<DiscoveredFolder> DiscoverStandardFolders();
    DiscoveredFolder CreateCustomFolderSelection(string path, string? displayName = null);
}
