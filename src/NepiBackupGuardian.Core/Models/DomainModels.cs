namespace NepiBackupGuardian.Core.Models;

public enum BackupJobStatus
{
    Pending,
    InProgress,
    Cancelled,
    CompletedUnverified,
    CompletedWithErrors,
    CompletedVerified,
    Failed,
    DestinationDisconnected
}

public enum FileEntryStatus
{
    Pending,
    Copied,
    Verified,
    Skipped,
    Failed,
    SourceChangedDuringBackup,
    HashMismatch
}

public enum SkipReason
{
    ReparsePointSkipped,
    Inaccessible,
    OverlappingSourceDuplicate,
    FileLocked,
    UserExcluded
}

public enum RestoreConflictPolicy
{
    Skip,
    RenameWithSuffix,
    Overwrite
}

public sealed record FileSnapshot(long SizeBytes, DateTimeOffset LastWriteUtc)
{
    public bool Matches(FileSnapshot other) =>
        SizeBytes == other.SizeBytes && LastWriteUtc == other.LastWriteUtc;
}

public sealed record MachineMetadata(string? MachineName, string? UserName);

public sealed record SourceRootEntry(
    string Id,
    string DisplayName,
    string OriginalPath,
    string RelativeRoot);

public sealed record BackupTotals(
    long DiscoveredFiles,
    long CopiedFiles,
    long VerifiedFiles,
    long SkippedFiles,
    long FailedFiles,
    long SourceChangedFiles,
    long TotalBytes);

public sealed record BackupFileEntry(
    string SourceRootId,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteUtc,
    string? Sha256,
    FileEntryStatus Status,
    string? Error = null);

public sealed record SkippedEntry(
    string OriginalPath,
    SkipReason Reason,
    string? Details = null);

public sealed record BackupHistoryRecord(
    string BackupId,
    string BackupRootPath,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? CompletedUtc,
    BackupJobStatus Status,
    BackupTotals Totals,
    string? ManifestPath);

public sealed record DestinationHealth(
    bool IsAccessible,
    bool IsWritable,
    long? FreeBytes,
    long? TotalBytes,
    string? FileSystemFormat,
    string? Error);

public sealed class DriveDisconnectedException : IOException
{
    public string DestinationPath { get; }

    public DriveDisconnectedException(string destinationPath, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        DestinationPath = destinationPath;
    }
}
