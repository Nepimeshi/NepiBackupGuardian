using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Engine;

public enum RestoreSessionStatus
{
    Pending,
    InProgress,
    CompletedVerified,
    Partial,
    Failed,
    Cancelled,
    SourceDisconnected,
    DestinationDisconnected
}

public enum RestoreFileOutcome
{
    Pending,
    RestoredVerified,
    SkippedConflict,
    SkippedSourceNotVerified,
    RejectedInvalidPath,
    RejectedReparsePoint,
    SourceMissing,
    SourceHashMismatch,
    DestinationHashMismatch,
    Failed
}

public enum RestoreStructureMode
{
    /// <summary>
    /// Places files under &lt;TargetRoot&gt;\&lt;SourceRoot.RelativeRoot&gt;\&lt;RelativePath&gt; to preserve structure and avoid collisions.
    /// </summary>
    PreserveSourceRootStructure,

    /// <summary>
    /// Places files directly under &lt;TargetRoot&gt;\&lt;RelativePath&gt;.
    /// </summary>
    RelativeToTargetRoot
}

public enum RestorePhase
{
    ValidatingManifest,
    Previewing,
    Restoring,
    Finalizing,
    Completed
}

public sealed record RestoreFileKey(string SourceRootId, string RelativePath);

public sealed record RestoreFolderKey(string SourceRootId, string RelativeFolderPath);

public sealed record RestoreSelection
{
    public bool IncludeAll { get; private init; }
    public IReadOnlyList<string> SourceRootIds { get; private init; } = [];
    public IReadOnlyList<RestoreFolderKey> Folders { get; private init; } = [];
    public IReadOnlyList<RestoreFileKey> Files { get; private init; } = [];

    public static RestoreSelection All() => new() { IncludeAll = true };

    public static RestoreSelection ForSourceRoots(IEnumerable<string> sourceRootIds) =>
        new() { SourceRootIds = sourceRootIds.ToList() };

    public static RestoreSelection ForFolders(IEnumerable<RestoreFolderKey> folders) =>
        new() { Folders = folders.ToList() };

    public static RestoreSelection ForFiles(IEnumerable<RestoreFileKey> files) =>
        new() { Files = files.ToList() };

    public bool IsEmpty => !IncludeAll && SourceRootIds.Count == 0 && Folders.Count == 0 && Files.Count == 0;
}

public sealed record RestoreRequest(
    string BackupRootPath,
    string TargetDirectoryPath,
    RestoreSelection Selection,
    RestoreConflictPolicy ConflictPolicy = RestoreConflictPolicy.Skip,
    bool ConfirmOverwrite = false,
    RestoreStructureMode StructureMode = RestoreStructureMode.PreserveSourceRootStructure,
    bool AllowUnverifiedSourceEntries = false,
    string? RestoreReportDirectory = null,
    int ProgressPersistIntervalFiles = 25,
    int BufferSizeBytes = 1024 * 1024,
    long SafetyMarginBytes = Security.SpaceGuard.DefaultSafetyMarginBytes,
    string AppVersion = "0.3.0");

public sealed record RestorePreviewItem(
    string SourceRootId,
    string RelativePath,
    string? SourceFullPath,
    string? TargetFullPath,
    long SizeBytes,
    string? ExpectedSha256,
    FileEntryStatus BackupEntryStatus,
    bool HasConflict,
    bool IsValid,
    string? Issue);

public sealed record RestorePreview(
    string BackupId,
    string BackupRootPath,
    string TargetDirectoryPath,
    IReadOnlyList<RestorePreviewItem> Items,
    long SelectedFiles,
    long ValidFiles,
    long ConflictFiles,
    long InvalidOrRejectedFiles,
    long MissingSourceFiles,
    long TotalBytes,
    long LargestFileBytes,
    bool ManifestIsValid,
    IReadOnlyList<Security.ManifestValidationIssue> ManifestIssues);

public sealed record RestoreFileResult(
    string SourceRootId,
    string RelativePath,
    string? ResolvedTargetPath,
    long SizeBytes,
    string? ExpectedSha256,
    string? ActualSha256,
    RestoreFileOutcome Outcome,
    string? Error = null);

public sealed record RestoreTotals(
    long SelectedFiles,
    long RestoredVerifiedFiles,
    long SkippedFiles,
    long FailedFiles,
    long RejectedFiles,
    long TotalBytesRestored);

public sealed record RestoreSessionReport
{
    public const string CurrentSchemaVersion = "1.0";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required string RestoreId { get; init; }
    public required string BackupId { get; init; }
    public required string BackupRootPath { get; init; }
    public required string TargetDirectoryPath { get; init; }
    public required DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }
    public required RestoreSessionStatus Status { get; init; }
    public required RestoreConflictPolicy ConflictPolicy { get; init; }
    public required RestoreTotals Totals { get; init; }
    public required IReadOnlyList<RestoreFileResult> Files { get; init; }
    public required string AppVersion { get; init; }
}

public sealed record RestoreProgressReport(
    RestorePhase Phase,
    string? CurrentFile,
    long ProcessedFiles,
    long TotalFiles,
    long ProcessedBytes,
    long TotalBytes,
    long FailedFiles);

public sealed record RestoreExecutionResult(
    RestoreSessionReport Report,
    string? ReportPath);

public interface IRestoreProgressStore
{
    Task SaveReportAsync(string reportDirectory, RestoreSessionReport report, CancellationToken cancellationToken = default);
    Task<RestoreSessionReport?> LoadReportAsync(string reportDirectory, CancellationToken cancellationToken = default);
}
