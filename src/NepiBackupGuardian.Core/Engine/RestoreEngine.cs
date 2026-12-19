using System.Security.Cryptography;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;

namespace NepiBackupGuardian.Core.Engine;

public sealed class RestoreEngine
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashProvider _hashProvider;
    private readonly IStorageInspector _storageInspector;
    private readonly IBackupProgressStore _manifestStore;
    private readonly IRestoreProgressStore _restoreProgressStore;

    public RestoreEngine(
        IFileSystem fileSystem,
        IHashProvider hashProvider,
        IStorageInspector storageInspector,
        IBackupProgressStore manifestStore,
        IRestoreProgressStore restoreProgressStore)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _hashProvider = hashProvider ?? throw new ArgumentNullException(nameof(hashProvider));
        _storageInspector = storageInspector ?? throw new ArgumentNullException(nameof(storageInspector));
        _manifestStore = manifestStore ?? throw new ArgumentNullException(nameof(manifestStore));
        _restoreProgressStore = restoreProgressStore ?? throw new ArgumentNullException(nameof(restoreProgressStore));
    }

    public async Task<RestorePreview> PreviewRestoreAsync(
        RestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BackupRootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TargetDirectoryPath);

        if (request.Selection.IsEmpty)
        {
            throw new ArgumentException("Restore selection is empty.", nameof(request));
        }

        if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath))
        {
            throw new DriveDisconnectedException(request.BackupRootPath, "Backup source location is not available.");
        }

        var manifest = await _manifestStore.LoadProgressAsync(request.BackupRootPath, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"No manifest.json found at '{request.BackupRootPath}'.");

        return BuildPreview(manifest, request);
    }

    public async Task<RestoreExecutionResult> ExecuteRestoreAsync(
        RestoreRequest request,
        IProgress<RestoreProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BackupRootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TargetDirectoryPath);

        if (request.Selection.IsEmpty)
        {
            throw new ArgumentException("Restore selection is empty.", nameof(request));
        }

        if (request.ConflictPolicy == RestoreConflictPolicy.Overwrite && !request.ConfirmOverwrite)
        {
            throw new InvalidOperationException(
                "Overwrite conflict policy requires explicit user confirmation (ConfirmOverwrite = true). Refusing to overwrite existing files silently.");
        }

        if (RecursionGuard.IsDestinationInsideAnySource(request.TargetDirectoryPath, [request.BackupRootPath], out _))
        {
            throw new InvalidOperationException(
                $"Unsafe restore target: target directory '{request.TargetDirectoryPath}' cannot be inside the backup directory '{request.BackupRootPath}'.");
        }

        progress?.Report(new RestoreProgressReport(RestorePhase.ValidatingManifest, null, 0, 0, 0, 0, 0));

        if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath))
        {
            throw new DriveDisconnectedException(request.BackupRootPath, "Backup source location is not available.");
        }

        var targetHealth = _storageInspector.InspectDestination(request.TargetDirectoryPath);
        if (!targetHealth.IsAccessible || !targetHealth.IsWritable)
        {
            throw new IOException(targetHealth.Error ?? "Restore target directory is not accessible or writable.");
        }

        var normalizedTargetRoot = PathGuard.NormalizeDirectoryPath(request.TargetDirectoryPath);
        if (_fileSystem.DirectoryExists(normalizedTargetRoot) && _fileSystem.IsReparsePoint(normalizedTargetRoot))
        {
            throw new InvalidOperationException($"Restore target directory '{normalizedTargetRoot}' is a reparse point / symbolic link and is refused for safety.");
        }

        var manifest = await _manifestStore.LoadProgressAsync(request.BackupRootPath, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"No manifest.json found at '{request.BackupRootPath}'.");

        var validation = ManifestValidator.ValidateForRestore(manifest);
        if (!validation.IsValid)
        {
            var summary = string.Join("; ", validation.Issues.Take(5).Select(i => $"{i.Field}: {i.Message}"));
            throw new InvalidDataException($"Backup manifest failed security validation: {summary}");
        }

        progress?.Report(new RestoreProgressReport(RestorePhase.Previewing, null, 0, 0, 0, 0, 0));
        var preview = BuildPreview(manifest, request);

        var spaceCheck = SpaceGuard.Evaluate(targetHealth, preview.TotalBytes, preview.LargestFileBytes, request.SafetyMarginBytes);
        if (!spaceCheck.HasSufficientSpace)
        {
            throw new IOException(spaceCheck.Warning ?? "Insufficient storage space at restore target.");
        }

        var restoreId = $"restore_{DateTimeOffset.UtcNow:yyyy-MM-ddTHH-mm-ssZ}_{Guid.NewGuid().ToString("N")[..8]}";
        var startedUtc = DateTimeOffset.UtcNow;
        var reportDir = string.IsNullOrWhiteSpace(request.RestoreReportDirectory)
            ? Path.Combine(normalizedTargetRoot, ".nepi_restore_reports", restoreId)
            : PathGuard.NormalizeDirectoryPath(request.RestoreReportDirectory);

        var results = preview.Items
            .Select(item => new RestoreFileResult(
                item.SourceRootId,
                item.RelativePath,
                item.TargetFullPath,
                item.SizeBytes,
                item.ExpectedSha256,
                ActualSha256: null,
                Outcome: RestoreFileOutcome.Pending))
            .ToList();

        var wasCancelled = false;
        var sourceDisconnected = false;
        var destinationDisconnected = false;
        long bytesRestored = 0;
        long failedCount = 0;
        var persistInterval = Math.Max(1, request.ProgressPersistIntervalFiles);

        RestoreSessionReport BuildReport(RestoreSessionStatus status, DateTimeOffset? completedUtc = null)
        {
            var totals = new RestoreTotals(
                SelectedFiles: results.Count,
                RestoredVerifiedFiles: results.Count(r => r.Outcome == RestoreFileOutcome.RestoredVerified),
                SkippedFiles: results.Count(r => r.Outcome is RestoreFileOutcome.SkippedConflict or RestoreFileOutcome.SkippedSourceNotVerified),
                FailedFiles: results.Count(r => r.Outcome is RestoreFileOutcome.Failed
                    or RestoreFileOutcome.SourceMissing
                    or RestoreFileOutcome.SourceHashMismatch
                    or RestoreFileOutcome.DestinationHashMismatch),
                RejectedFiles: results.Count(r => r.Outcome is RestoreFileOutcome.RejectedInvalidPath or RestoreFileOutcome.RejectedReparsePoint),
                TotalBytesRestored: bytesRestored);

            return new RestoreSessionReport
            {
                RestoreId = restoreId,
                BackupId = manifest.BackupId,
                BackupRootPath = PathGuard.NormalizeDirectoryPath(request.BackupRootPath),
                TargetDirectoryPath = normalizedTargetRoot,
                StartedUtc = startedUtc,
                CompletedUtc = completedUtc,
                Status = status,
                ConflictPolicy = request.ConflictPolicy,
                Totals = totals,
                Files = results,
                AppVersion = request.AppVersion
            };
        }

        // Persist initial InProgress report
        await TrySaveReportAsync(reportDir, BuildReport(RestoreSessionStatus.InProgress), CancellationToken.None).ConfigureAwait(false);

        for (var i = 0; i < preview.Items.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath))
            {
                sourceDisconnected = true;
                break;
            }

            if (!_storageInspector.IsDestinationAvailable(normalizedTargetRoot))
            {
                destinationDisconnected = true;
                break;
            }

            var item = preview.Items[i];
            if (!item.IsValid || item.SourceFullPath is null || item.TargetFullPath is null)
            {
                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.RejectedInvalidPath,
                    Error = item.Issue ?? "Invalid source or target path."
                };
                failedCount++;
                continue;
            }

            if (!request.AllowUnverifiedSourceEntries && item.BackupEntryStatus != FileEntryStatus.Verified)
            {
                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.SkippedSourceNotVerified,
                    Error = $"Backup entry status is '{item.BackupEntryStatus}', not Verified."
                };
                continue;
            }

            if (!ManifestValidator.IsValidSha256Hex(item.ExpectedSha256))
            {
                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.RejectedInvalidPath,
                    Error = "Manifest entry is missing a valid SHA-256 hash."
                };
                failedCount++;
                continue;
            }

            // Reject reparse points in backup source path chain
            if (PathGuard.HasReparsePointInChain(request.BackupRootPath, item.SourceFullPath, _fileSystem, out var srcReparse))
            {
                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.RejectedReparsePoint,
                    Error = $"Backup source path contains reparse point: '{srcReparse}'."
                };
                failedCount++;
                continue;
            }

            if (!_fileSystem.FileExists(item.SourceFullPath))
            {
                if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath))
                {
                    sourceDisconnected = true;
                    break;
                }

                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.SourceMissing,
                    Error = "Backup file is missing from the backup location."
                };
                failedCount++;
                continue;
            }

            // Reject reparse points in restore target path chain
            if (PathGuard.HasReparsePointInChain(normalizedTargetRoot, item.TargetFullPath, _fileSystem, out var dstReparse))
            {
                results[i] = results[i] with
                {
                    Outcome = RestoreFileOutcome.RejectedReparsePoint,
                    Error = $"Restore target path contains reparse point: '{dstReparse}'."
                };
                failedCount++;
                continue;
            }

            var finalTargetPath = item.TargetFullPath;
            if (_fileSystem.FileExists(finalTargetPath))
            {
                switch (request.ConflictPolicy)
                {
                    case RestoreConflictPolicy.Skip:
                        results[i] = results[i] with
                        {
                            Outcome = RestoreFileOutcome.SkippedConflict,
                            Error = "Target file already exists (policy: Skip)."
                        };
                        continue;

                    case RestoreConflictPolicy.RenameWithSuffix:
                        finalTargetPath = ResolveUniqueRenamedPath(finalTargetPath);
                        if (PathGuard.HasReparsePointInChain(normalizedTargetRoot, finalTargetPath, _fileSystem, out var renamedReparse))
                        {
                            results[i] = results[i] with
                            {
                                ResolvedTargetPath = finalTargetPath,
                                Outcome = RestoreFileOutcome.RejectedReparsePoint,
                                Error = $"Renamed target path contains reparse point: '{renamedReparse}'."
                            };
                            failedCount++;
                            continue;
                        }
                        break;

                    case RestoreConflictPolicy.Overwrite:
                        // Explicit ConfirmOverwrite was already enforced before starting.
                        break;
                }
            }

            var partPath = finalTargetPath + $".nepi_{restoreId}.part";
            try
            {
                // STEP 1: Verify backup source file against manifest SHA-256 BEFORE writing target
                var preVerifyHash = await _hashProvider.ComputeFileSha256Async(item.SourceFullPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(preVerifyHash, item.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    results[i] = results[i] with
                    {
                        ResolvedTargetPath = finalTargetPath,
                        ActualSha256 = preVerifyHash,
                        Outcome = RestoreFileOutcome.SourceHashMismatch,
                        Error = $"Backup file SHA-256 mismatch before restore. Expected '{item.ExpectedSha256}', got '{preVerifyHash}'."
                    };
                    failedCount++;
                    continue;
                }

                // STEP 2: Create target directory and re-check for reparse points
                var targetDir = Path.GetDirectoryName(finalTargetPath);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    _fileSystem.CreateDirectory(targetDir);
                    if (PathGuard.HasReparsePointInChain(normalizedTargetRoot, finalTargetPath, _fileSystem, out var postMkdirReparse))
                    {
                        results[i] = results[i] with
                        {
                            ResolvedTargetPath = finalTargetPath,
                            Outcome = RestoreFileOutcome.RejectedReparsePoint,
                            Error = $"Target path became a reparse point: '{postMkdirReparse}'."
                        };
                        failedCount++;
                        continue;
                    }
                }

                // STEP 3: Stream copy to temporary .part file with bounded memory
                var (streamHash, copiedBytes) = await CopyAndHashAsync(
                    item.SourceFullPath,
                    partPath,
                    request.BufferSizeBytes,
                    cancellationToken).ConfigureAwait(false);

                if (!string.Equals(streamHash, item.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeletePartFile(partPath);
                    results[i] = results[i] with
                    {
                        ResolvedTargetPath = finalTargetPath,
                        ActualSha256 = streamHash,
                        Outcome = RestoreFileOutcome.SourceHashMismatch,
                        Error = "Backup file changed or failed integrity check during streaming copy."
                    };
                    failedCount++;
                    continue;
                }

                // STEP 4: Independently verify written .part file BEFORE promoting to final destination
                var verifiedDestHash = await _hashProvider.ComputeFileSha256Async(partPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(verifiedDestHash, item.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeletePartFile(partPath);
                    results[i] = results[i] with
                    {
                        ResolvedTargetPath = finalTargetPath,
                        ActualSha256 = verifiedDestHash,
                        Outcome = RestoreFileOutcome.DestinationHashMismatch,
                        Error = $"Restored .part file SHA-256 mismatch. Expected '{item.ExpectedSha256}', got '{verifiedDestHash}'."
                    };
                    failedCount++;
                    continue;
                }

                // STEP 5: Promote atomically only after independent verification succeeds
                var allowOverwrite = request.ConflictPolicy == RestoreConflictPolicy.Overwrite && request.ConfirmOverwrite;
                _fileSystem.MoveAtomic(partPath, finalTargetPath, overwrite: allowOverwrite);

                var sourceSnapshot = _fileSystem.GetFileSnapshot(item.SourceFullPath);
                _fileSystem.SetLastWriteTimeUtc(finalTargetPath, sourceSnapshot.LastWriteUtc);

                bytesRestored += copiedBytes;
                results[i] = results[i] with
                {
                    ResolvedTargetPath = finalTargetPath,
                    SizeBytes = copiedBytes,
                    ActualSha256 = verifiedDestHash,
                    Outcome = RestoreFileOutcome.RestoredVerified,
                    Error = null
                };
            }
            catch (OperationCanceledException)
            {
                TryDeletePartFile(partPath);
                wasCancelled = true;
                break;
            }
            catch (DriveDisconnectedException ex)
            {
                TryDeletePartFile(partPath);
                if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath) ||
                    string.Equals(ex.DestinationPath, request.BackupRootPath, StringComparison.OrdinalIgnoreCase))
                {
                    sourceDisconnected = true;
                }
                else
                {
                    destinationDisconnected = true;
                }
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDeletePartFile(partPath);
                if (!_storageInspector.IsDestinationAvailable(request.BackupRootPath))
                {
                    sourceDisconnected = true;
                    break;
                }

                if (!_storageInspector.IsDestinationAvailable(normalizedTargetRoot))
                {
                    destinationDisconnected = true;
                    break;
                }

                results[i] = results[i] with
                {
                    ResolvedTargetPath = finalTargetPath,
                    Outcome = RestoreFileOutcome.Failed,
                    Error = ex.Message
                };
                failedCount++;
            }

            progress?.Report(new RestoreProgressReport(
                RestorePhase.Restoring,
                finalTargetPath,
                i + 1,
                preview.Items.Count,
                bytesRestored,
                preview.TotalBytes,
                failedCount));

            if ((i + 1) % persistInterval == 0 && !destinationDisconnected)
            {
                await TrySaveReportAsync(reportDir, BuildReport(RestoreSessionStatus.InProgress), CancellationToken.None).ConfigureAwait(false);
            }
        }

        progress?.Report(new RestoreProgressReport(
            RestorePhase.Finalizing,
            null,
            results.Count,
            results.Count,
            bytesRestored,
            preview.TotalBytes,
            failedCount));

        var finalStatus = DetermineFinalStatus(results, wasCancelled, sourceDisconnected, destinationDisconnected);
        var finalReport = BuildReport(finalStatus, DateTimeOffset.UtcNow);
        string? savedReportPath = null;

        if (!destinationDisconnected)
        {
            var saved = await TrySaveReportAsync(reportDir, finalReport, CancellationToken.None).ConfigureAwait(false);
            if (saved)
            {
                savedReportPath = Path.Combine(reportDir, "restore-report.json");
            }
        }

        progress?.Report(new RestoreProgressReport(
            RestorePhase.Completed,
            null,
            results.Count,
            results.Count,
            bytesRestored,
            preview.TotalBytes,
            failedCount));

        return new RestoreExecutionResult(finalReport, savedReportPath);
    }

    public static RestoreSessionStatus DetermineFinalStatus(
        IReadOnlyCollection<RestoreFileResult> results,
        bool wasCancelled,
        bool sourceDisconnected,
        bool destinationDisconnected)
    {
        if (sourceDisconnected)
        {
            return RestoreSessionStatus.SourceDisconnected;
        }

        if (destinationDisconnected)
        {
            return RestoreSessionStatus.DestinationDisconnected;
        }

        if (wasCancelled)
        {
            return RestoreSessionStatus.Cancelled;
        }

        var restored = results.Count(r => r.Outcome == RestoreFileOutcome.RestoredVerified);
        var bad = results.Count(r => r.Outcome is RestoreFileOutcome.Failed
            or RestoreFileOutcome.SourceMissing
            or RestoreFileOutcome.SourceHashMismatch
            or RestoreFileOutcome.DestinationHashMismatch
            or RestoreFileOutcome.RejectedInvalidPath
            or RestoreFileOutcome.RejectedReparsePoint
            or RestoreFileOutcome.Pending);

        if (bad > 0)
        {
            return restored > 0 ? RestoreSessionStatus.Partial : RestoreSessionStatus.Failed;
        }

        return RestoreSessionStatus.CompletedVerified;
    }

    private RestorePreview BuildPreview(BackupManifest manifest, RestoreRequest request)
    {
        var validation = ManifestValidator.ValidateForRestore(manifest);
        var rootLookup = manifest.SourceRoots?.ToDictionary(r => r.Id, StringComparer.Ordinal)
            ?? new Dictionary<string, SourceRootEntry>(StringComparer.Ordinal);

        var selectedEntries = FilterEntries(manifest.Files ?? [], request.Selection);
        var normalizedBackupRoot = PathGuard.NormalizeDirectoryPath(request.BackupRootPath);
        var normalizedTargetRoot = PathGuard.NormalizeDirectoryPath(request.TargetDirectoryPath);

        var items = new List<RestorePreviewItem>();
        long validCount = 0;
        long conflictCount = 0;
        long invalidCount = 0;
        long missingCount = 0;
        long totalBytes = 0;
        long largestFile = 0;

        foreach (var entry in selectedEntries)
        {
            if (!rootLookup.TryGetValue(entry.SourceRootId, out var root))
            {
                invalidCount++;
                items.Add(new RestorePreviewItem(entry.SourceRootId, entry.RelativePath, null, null, entry.SizeBytes, entry.Sha256, entry.Status, false, false, $"Unknown source root '{entry.SourceRootId}'."));
                continue;
            }

            var rootSegmentError = PathGuard.ValidateSegment(root.RelativeRoot);
            if (rootSegmentError is not null)
            {
                invalidCount++;
                items.Add(new RestorePreviewItem(entry.SourceRootId, entry.RelativePath, null, null, entry.SizeBytes, entry.Sha256, entry.Status, false, false, $"Invalid source root folder: {rootSegmentError}"));
                continue;
            }

            var srcCheck = PathGuard.ValidateRestorePath(
                normalizedBackupRoot,
                Path.Combine(root.RelativeRoot, entry.RelativePath));

            var targetRelative = request.StructureMode == RestoreStructureMode.PreserveSourceRootStructure
                ? Path.Combine(root.RelativeRoot, entry.RelativePath)
                : entry.RelativePath;

            var dstCheck = PathGuard.ValidateRestorePath(normalizedTargetRoot, targetRelative);

            if (!srcCheck.IsValid || !dstCheck.IsValid)
            {
                invalidCount++;
                items.Add(new RestorePreviewItem(
                    entry.SourceRootId,
                    entry.RelativePath,
                    srcCheck.ResolvedPath,
                    dstCheck.ResolvedPath,
                    entry.SizeBytes,
                    entry.Sha256,
                    entry.Status,
                    false,
                    false,
                    srcCheck.Error ?? dstCheck.Error));
                continue;
            }

            var sourceExists = _fileSystem.FileExists(srcCheck.ResolvedPath!);
            if (!sourceExists)
            {
                missingCount++;
            }

            var hasConflict = _fileSystem.FileExists(dstCheck.ResolvedPath!);
            if (hasConflict)
            {
                conflictCount++;
            }

            validCount++;
            totalBytes += Math.Max(0, entry.SizeBytes);
            if (entry.SizeBytes > largestFile)
            {
                largestFile = entry.SizeBytes;
            }

            items.Add(new RestorePreviewItem(
                entry.SourceRootId,
                entry.RelativePath,
                srcCheck.ResolvedPath,
                dstCheck.ResolvedPath,
                entry.SizeBytes,
                entry.Sha256,
                entry.Status,
                hasConflict,
                true,
                sourceExists ? null : "Backup file missing."));
        }

        return new RestorePreview(
            manifest.BackupId ?? string.Empty,
            normalizedBackupRoot,
            normalizedTargetRoot,
            items,
            selectedEntries.Count,
            validCount,
            conflictCount,
            invalidCount,
            missingCount,
            totalBytes,
            largestFile,
            validation.IsValid,
            validation.Issues);
    }

    private static IReadOnlyList<BackupFileEntry> FilterEntries(
        IReadOnlyList<BackupFileEntry> entries,
        RestoreSelection selection)
    {
        if (selection.IncludeAll)
        {
            return entries;
        }

        var rootSet = new HashSet<string>(selection.SourceRootIds, StringComparer.Ordinal);
        var fileSet = new HashSet<string>(
            selection.Files.Select(f => $"{f.SourceRootId}|{NormalizeRel(f.RelativePath)}"),
            StringComparer.OrdinalIgnoreCase);

        var folders = selection.Folders
            .Select(f => (f.SourceRootId, Prefix: NormalizeRel(f.RelativeFolderPath).TrimEnd('\\') + "\\"))
            .ToList();

        return entries.Where(e =>
        {
            if (rootSet.Contains(e.SourceRootId))
            {
                return true;
            }

            var normRel = NormalizeRel(e.RelativePath);
            if (fileSet.Contains($"{e.SourceRootId}|{normRel}"))
            {
                return true;
            }

            return folders.Any(f =>
                string.Equals(f.SourceRootId, e.SourceRootId, StringComparison.Ordinal) &&
                normRel.StartsWith(f.Prefix, StringComparison.OrdinalIgnoreCase));
        }).ToList();
    }

    private static string NormalizeRel(string path) => path.Replace('/', '\\');

    private string ResolveUniqueRenamedPath(string targetPath)
    {
        var dir = Path.GetDirectoryName(targetPath) ?? string.Empty;
        var nameWithoutExt = Path.GetFileNameWithoutExtension(targetPath);
        var ext = Path.GetExtension(targetPath);

        for (var n = 1; n <= 10_000; n++)
        {
            var candidate = Path.Combine(dir, $"{nameWithoutExt} ({n}){ext}");
            if (!_fileSystem.FileExists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(dir, $"{nameWithoutExt}_{Guid.NewGuid():N}{ext}");
    }

    private async Task<(string Sha256, long BytesCopied)> CopyAndHashAsync(
        string sourcePath,
        string destinationPartPath,
        int bufferSizeBytes,
        CancellationToken cancellationToken)
    {
        var bufferSize = Math.Clamp(bufferSizeBytes, 64 * 1024, 4 * 1024 * 1024);
        var buffer = new byte[bufferSize];
        long totalRead = 0;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var sourceStream = _fileSystem.OpenRead(sourcePath);
        await using var destStream = _fileSystem.OpenWriteNew(destinationPartPath);

        int bytesRead;
        while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.AppendData(buffer, 0, bytesRead);
            await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            totalRead += bytesRead;
        }

        await destStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        var hashHex = Convert.ToHexStringLower(hasher.GetHashAndReset());
        return (hashHex, totalRead);
    }

    private async Task<bool> TrySaveReportAsync(string reportDirectory, RestoreSessionReport report, CancellationToken cancellationToken)
    {
        try
        {
            await _restoreProgressStore.SaveReportAsync(reportDirectory, report, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void TryDeletePartFile(string partPath)
    {
        try
        {
            if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }
        }
        catch
        {
            // Best-effort cleanup of temporary .part file only.
        }
    }
}
