using System.Security.Cryptography;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;

namespace NepiBackupGuardian.Core.Engine;

public sealed class BackupEngine
{
    private readonly IFileSystem _fileSystem;
    private readonly IHashProvider _hashProvider;
    private readonly IStorageInspector _storageInspector;
    private readonly IBackupProgressStore _progressStore;

    public BackupEngine(
        IFileSystem fileSystem,
        IHashProvider hashProvider,
        IStorageInspector storageInspector,
        IBackupProgressStore progressStore)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _hashProvider = hashProvider ?? throw new ArgumentNullException(nameof(hashProvider));
        _storageInspector = storageInspector ?? throw new ArgumentNullException(nameof(storageInspector));
        _progressStore = progressStore ?? throw new ArgumentNullException(nameof(progressStore));
    }

    public Task<BackupPreview> ScanAndPreviewAsync(
        IReadOnlyList<string> sourcePaths,
        IProgress<BackupScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);

        return Task.Run(() =>
        {
            var uniqueInputs = sourcePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(PathGuard.NormalizeDirectoryPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var overlaps = SourceOverlapGuard.FindOverlaps(uniqueInputs);
            var nestedDuplicates = new HashSet<string>(
                overlaps.Where(o => !o.IsExactDuplicate).Select(o => PathGuard.NormalizeDirectoryPath(o.ChildOrDuplicatePath)),
                StringComparer.OrdinalIgnoreCase);

            var sourceRoots = new List<SourceRootEntry>();
            var files = new List<ScannedFile>();
            var skipped = new List<SkippedEntry>();
            long totalBytes = 0;
            long largestFileBytes = 0;
            long inaccessibleCount = 0;

            for (var i = 0; i < uniqueInputs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var rootPath = uniqueInputs[i];
                if (nestedDuplicates.Contains(rootPath))
                {
                    skipped.Add(new SkippedEntry(rootPath, SkipReason.OverlappingSourceDuplicate, "Nested inside another selected source root."));
                    continue;
                }

                var displayName = Path.GetFileName(rootPath);
                if (string.IsNullOrEmpty(displayName))
                {
                    displayName = $"Root{i}";
                }

                var rootId = $"src-{i}";
                var relativeRoot = $"{rootId}_{SanitizeFolderName(displayName)}";
                sourceRoots.Add(new SourceRootEntry(rootId, displayName, rootPath, relativeRoot));

                if (!_fileSystem.DirectoryExists(rootPath))
                {
                    inaccessibleCount++;
                    skipped.Add(new SkippedEntry(rootPath, SkipReason.Inaccessible, "Source directory does not exist."));
                    continue;
                }

                var stack = new Stack<string>();
                stack.Push(rootPath);

                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var currentDir = stack.Pop();

                    bool isReparse;
                    try
                    {
                        isReparse = _fileSystem.IsReparsePoint(currentDir);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        inaccessibleCount++;
                        skipped.Add(new SkippedEntry(currentDir, SkipReason.Inaccessible, ex.Message));
                        continue;
                    }

                    if (isReparse)
                    {
                        skipped.Add(new SkippedEntry(currentDir, SkipReason.ReparsePointSkipped, "Directory is a symbolic link or reparse point."));
                        continue;
                    }

                    IEnumerable<string> subDirs;
                    try
                    {
                        subDirs = _fileSystem.EnumerateDirectories(currentDir).ToList();
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        inaccessibleCount++;
                        skipped.Add(new SkippedEntry(currentDir, SkipReason.Inaccessible, ex.Message));
                        continue;
                    }

                    foreach (var subDir in subDirs)
                    {
                        stack.Push(subDir);
                    }

                    IEnumerable<string> dirFiles;
                    try
                    {
                        dirFiles = _fileSystem.EnumerateFiles(currentDir).ToList();
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        inaccessibleCount++;
                        skipped.Add(new SkippedEntry(currentDir, SkipReason.Inaccessible, ex.Message));
                        continue;
                    }

                    foreach (var file in dirFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            if (_fileSystem.IsReparsePoint(file))
                            {
                                skipped.Add(new SkippedEntry(file, SkipReason.ReparsePointSkipped, "File is a symbolic link or reparse point."));
                                continue;
                            }

                            var snapshot = _fileSystem.GetFileSnapshot(file);
                            var relPath = Path.GetRelativePath(rootPath, file);
                            files.Add(new ScannedFile(rootId, file, relPath, snapshot.SizeBytes, snapshot.LastWriteUtc));
                            totalBytes += snapshot.SizeBytes;
                            if (snapshot.SizeBytes > largestFileBytes)
                            {
                                largestFileBytes = snapshot.SizeBytes;
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            inaccessibleCount++;
                            skipped.Add(new SkippedEntry(file, SkipReason.Inaccessible, ex.Message));
                        }

                        progress?.Report(new BackupScanProgress(file, files.Count, totalBytes, skipped.Count, inaccessibleCount));
                    }
                }
            }

            return new BackupPreview(
                sourceRoots,
                files,
                skipped,
                overlaps,
                files.Count,
                totalBytes,
                largestFileBytes,
                inaccessibleCount);
        }, cancellationToken);
    }

    public async Task<BackupExecutionResult> ExecuteBackupAsync(
        BackupRequest request,
        IProgress<BackupProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationParentPath);

        if (request.SourcePaths.Count == 0)
        {
            throw new ArgumentException("At least one source directory is required.", nameof(request));
        }

        progress?.Report(new BackupProgressReport(BackupPhase.Validating, null, 0, 0, 0, 0, 0));

        if (RecursionGuard.IsDestinationInsideAnySource(request.DestinationParentPath, request.SourcePaths, out var conflictingSource))
        {
            throw new InvalidOperationException(
                $"Recursive backup blocked: destination '{request.DestinationParentPath}' is inside source '{conflictingSource}'.");
        }

        var health = _storageInspector.InspectDestination(request.DestinationParentPath);
        if (!health.IsAccessible || !health.IsWritable)
        {
            throw new IOException(health.Error ?? "Destination is not accessible or writable.");
        }

        progress?.Report(new BackupProgressReport(BackupPhase.Scanning, null, 0, 0, 0, 0, 0));
        var preview = await ScanAndPreviewAsync(request.SourcePaths, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (request.ExcludedFilePaths is { Count: > 0 })
        {
            var excludedSet = new HashSet<string>(
                request.ExcludedFilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath),
                StringComparer.OrdinalIgnoreCase);

            var kept = new List<ScannedFile>();
            var extraSkipped = new List<SkippedEntry>(preview.SkippedEntries);
            long keptBytes = 0;
            long keptLargest = 0;

            foreach (var f in preview.Files)
            {
                if (excludedSet.Contains(Path.GetFullPath(f.FullPath)))
                {
                    extraSkipped.Add(new SkippedEntry(f.FullPath, SkipReason.UserExcluded, "Deselected by user before backup."));
                    continue;
                }

                kept.Add(f);
                keptBytes += f.SizeBytes;
                if (f.SizeBytes > keptLargest)
                {
                    keptLargest = f.SizeBytes;
                }
            }

            preview = preview with
            {
                Files = kept,
                SkippedEntries = extraSkipped,
                TotalFiles = kept.Count,
                TotalBytes = keptBytes,
                LargestFileBytes = keptLargest
            };
        }

        // Hard preflight FAT32 individual file-size limit check (4,294,967,295 bytes max)
        var oversized = SpaceGuard.FindOversizedFilesForFat32(
            preview.Files.Select(f => (f.FullPath, f.RelativePath, f.SizeBytes)),
            health.FileSystemFormat);

        if (oversized.Count > 0)
        {
            var listSummary = string.Join(", ", oversized.Take(5).Select(o => $"{o.RelativePath} ({o.SizeBytes:N0} bytes)"));
            var suffix = oversized.Count > 5 ? $" and {oversized.Count - 5} more" : string.Empty;
            throw new Fat32FileSizeLimitException(
                oversized,
                $"FAT32 destination cannot store individual files larger than {SpaceGuard.Fat32MaxFileSizeBytes:N0} bytes. Affected file(s): {listSummary}{suffix}.");
        }

        var spaceCheck = SpaceGuard.Evaluate(health, preview.TotalBytes, preview.LargestFileBytes, request.SafetyMarginBytes);
        if (!spaceCheck.HasSufficientSpace)
        {
            throw new IOException(spaceCheck.Warning ?? "Insufficient storage space at destination.");
        }

        var backupId = $"{DateTimeOffset.UtcNow:yyyy-MM-ddTHH-mm-ssZ}_{Guid.NewGuid().ToString("N")[..8]}";
        var folderName = string.IsNullOrWhiteSpace(request.CustomBackupFolderName)
            ? $"NepiBackup_{backupId}"
            : SanitizeFolderName(request.CustomBackupFolderName);

        var backupRootPath = Path.Combine(PathGuard.NormalizeDirectoryPath(request.DestinationParentPath), folderName);
        if (_fileSystem.DirectoryExists(backupRootPath))
        {
            throw new IOException($"Backup folder '{backupRootPath}' already exists. Refusing to overwrite existing data.");
        }

        _fileSystem.CreateDirectory(backupRootPath);

        var createdUtc = DateTimeOffset.UtcNow;
        var machine = request.IncludeMachineMetadata
            ? new MachineMetadata(Environment.MachineName, Environment.UserName)
            : null;

        var rootLookup = preview.SourceRoots.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var entries = preview.Files
            .Select(f => new BackupFileEntry(
                f.SourceRootId,
                f.RelativePath,
                f.SizeBytes,
                f.LastWriteUtc,
                Sha256: null,
                Status: FileEntryStatus.Pending))
            .ToList();

        var skipped = preview.SkippedEntries.ToList();
        var wasCancelled = false;
        var destinationDisconnected = false;
        long processedBytes = 0;
        long failedFiles = 0;
        var persistInterval = Math.Max(1, request.ProgressPersistIntervalFiles);

        BackupManifest BuildManifest(BackupJobStatus status, DateTimeOffset? completedUtc = null)
        {
            var totals = new BackupTotals(
                DiscoveredFiles: entries.Count,
                CopiedFiles: entries.Count(e => e.Status is FileEntryStatus.Copied or FileEntryStatus.Verified),
                VerifiedFiles: entries.Count(e => e.Status == FileEntryStatus.Verified),
                SkippedFiles: skipped.Count,
                FailedFiles: entries.Count(e => e.Status is FileEntryStatus.Failed or FileEntryStatus.HashMismatch),
                SourceChangedFiles: entries.Count(e => e.Status == FileEntryStatus.SourceChangedDuringBackup),
                TotalBytes: preview.TotalBytes);

            return new BackupManifest
            {
                BackupId = backupId,
                CreatedUtc = createdUtc,
                CompletedUtc = completedUtc,
                Status = status,
                Machine = machine,
                SourceRoots = preview.SourceRoots,
                Totals = totals,
                Files = entries,
                SkippedEntries = skipped,
                AppVersion = request.AppVersion
            };
        }

        // Persist initial InProgress manifest
        await _progressStore.SaveProgressAsync(backupRootPath, BuildManifest(BackupJobStatus.InProgress), cancellationToken).ConfigureAwait(false);

        // COPY PHASE
        for (var i = 0; i < preview.Files.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            if (!_storageInspector.IsDestinationAvailable(backupRootPath))
            {
                destinationDisconnected = true;
                break;
            }

            var scanned = preview.Files[i];
            var root = rootLookup[scanned.SourceRootId];
            var destFinalPath = Path.Combine(backupRootPath, root.RelativeRoot, scanned.RelativePath);
            var destPartPath = destFinalPath + ".part";
            var destDir = Path.GetDirectoryName(destFinalPath);

            try
            {
                if (!string.IsNullOrEmpty(destDir))
                {
                    _fileSystem.CreateDirectory(destDir);
                }

                var beforeSnapshot = _fileSystem.GetFileSnapshot(scanned.FullPath);
                var (sourceHash, copiedBytes) = await CopyAndHashAsync(
                    scanned.FullPath,
                    destPartPath,
                    request.BufferSizeBytes,
                    cancellationToken).ConfigureAwait(false);

                var afterSnapshot = _fileSystem.GetFileSnapshot(scanned.FullPath);
                if (SourceModificationGuard.HasChanged(beforeSnapshot, afterSnapshot))
                {
                    TryDeletePartFile(destPartPath);
                    entries[i] = entries[i] with
                    {
                        Status = FileEntryStatus.SourceChangedDuringBackup,
                        Error = "Source file size or last-write timestamp changed during copy."
                    };
                    failedFiles++;
                }
                else
                {
                    _fileSystem.MoveAtomic(destPartPath, destFinalPath, overwrite: false);
                    _fileSystem.SetLastWriteTimeUtc(destFinalPath, beforeSnapshot.LastWriteUtc);
                    entries[i] = entries[i] with
                    {
                        SizeBytes = copiedBytes,
                        LastWriteUtc = beforeSnapshot.LastWriteUtc,
                        Sha256 = sourceHash,
                        Status = FileEntryStatus.Copied,
                        Error = null
                    };
                    processedBytes += copiedBytes;
                }
            }
            catch (OperationCanceledException)
            {
                TryDeletePartFile(destPartPath);
                wasCancelled = true;
                break;
            }
            catch (DriveDisconnectedException)
            {
                destinationDisconnected = true;
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDeletePartFile(destPartPath);
                if (!_storageInspector.IsDestinationAvailable(backupRootPath))
                {
                    destinationDisconnected = true;
                    break;
                }

                entries[i] = entries[i] with
                {
                    Status = FileEntryStatus.Failed,
                    Error = ex.Message
                };
                failedFiles++;
            }

            progress?.Report(new BackupProgressReport(
                BackupPhase.Copying,
                scanned.FullPath,
                i + 1,
                preview.Files.Count,
                processedBytes,
                preview.TotalBytes,
                failedFiles));

            if ((i + 1) % persistInterval == 0 && !destinationDisconnected)
            {
                await TrySaveProgressAsync(backupRootPath, BuildManifest(BackupJobStatus.InProgress), CancellationToken.None).ConfigureAwait(false);
            }
        }

        // VERIFY PHASE (independent re-read of copied destination files)
        if (!wasCancelled && !destinationDisconnected)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i].Status != FileEntryStatus.Copied)
                {
                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                if (!_storageInspector.IsDestinationAvailable(backupRootPath))
                {
                    destinationDisconnected = true;
                    break;
                }

                var entry = entries[i];
                var root = rootLookup[entry.SourceRootId];
                var destFinalPath = Path.Combine(backupRootPath, root.RelativeRoot, entry.RelativePath);

                try
                {
                    var destHash = await _hashProvider.ComputeFileSha256Async(destFinalPath, cancellationToken).ConfigureAwait(false);
                    if (string.Equals(destHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        entries[i] = entry with { Status = FileEntryStatus.Verified, Error = null };
                    }
                    else
                    {
                        entries[i] = entry with
                        {
                            Status = FileEntryStatus.HashMismatch,
                            Error = $"SHA-256 mismatch. Expected '{entry.Sha256}', got '{destHash}'."
                        };
                        failedFiles++;
                    }
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (!_storageInspector.IsDestinationAvailable(backupRootPath))
                    {
                        destinationDisconnected = true;
                        break;
                    }

                    entries[i] = entry with
                    {
                        Status = FileEntryStatus.Failed,
                        Error = $"Verification read failed: {ex.Message}"
                    };
                    failedFiles++;
                }

                progress?.Report(new BackupProgressReport(
                    BackupPhase.Verifying,
                    destFinalPath,
                    i + 1,
                    entries.Count,
                    processedBytes,
                    preview.TotalBytes,
                    failedFiles));
            }
        }

        // FINALIZE
        progress?.Report(new BackupProgressReport(
            BackupPhase.Finalizing,
            null,
            entries.Count,
            entries.Count,
            processedBytes,
            preview.TotalBytes,
            failedFiles));

        var finalStatus = BackupManifestSerializer.DetermineFinalStatus(entries, wasCancelled, destinationDisconnected);
        var finalManifest = BuildManifest(finalStatus, DateTimeOffset.UtcNow);
        var manifestPath = Path.Combine(backupRootPath, "manifest.json");

        if (!destinationDisconnected)
        {
            await TrySaveProgressAsync(backupRootPath, finalManifest, CancellationToken.None).ConfigureAwait(false);
        }

        progress?.Report(new BackupProgressReport(
            BackupPhase.Completed,
            null,
            entries.Count,
            entries.Count,
            processedBytes,
            preview.TotalBytes,
            failedFiles));

        return new BackupExecutionResult(finalManifest, backupRootPath, manifestPath);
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

    private async Task TrySaveProgressAsync(string backupRootPath, BackupManifest manifest, CancellationToken cancellationToken)
    {
        try
        {
            await _progressStore.SaveProgressAsync(backupRootPath, manifest, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Destination may have disconnected during progress write; final status handles disconnection.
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
            // Best-effort cleanup of incomplete .part file only. Never touches source files.
        }
    }

    private static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var cleaned = new string(chars).Trim().TrimEnd('.');
        return string.IsNullOrEmpty(cleaned) ? "folder" : cleaned;
    }
}
