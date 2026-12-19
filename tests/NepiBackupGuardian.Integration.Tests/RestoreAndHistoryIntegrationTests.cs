using System.Text;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Infrastructure;
using Xunit;

namespace NepiBackupGuardian.Integration.Tests;

public sealed class RestoreAndHistoryIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    public RestoreAndHistoryIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"NepiRestoreTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp directory.
        }
    }

    private string CreateDir(string relative)
    {
        var path = Path.Combine(_tempRoot, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    private static BackupEngine CreateBackupEngine() =>
        new(new WindowsFileSystem(), new StreamingSha256Provider(), new WindowsStorageInspector(), new JsonBackupProgressStore());

    private static RestoreEngine CreateRestoreEngine(
        IFileSystem? fileSystem = null,
        IHashProvider? hashProvider = null,
        IStorageInspector? storageInspector = null,
        IBackupProgressStore? manifestStore = null,
        IRestoreProgressStore? restoreProgressStore = null) =>
        new(
            fileSystem ?? new WindowsFileSystem(),
            hashProvider ?? new StreamingSha256Provider(),
            storageInspector ?? new WindowsStorageInspector(),
            manifestStore ?? new JsonBackupProgressStore(),
            restoreProgressStore ?? new JsonRestoreProgressStore());

    private async Task<BackupExecutionResult> CreateSampleBackupAsync(string name, Dictionary<string, byte[]> files)
    {
        var src = CreateDir($"src_{name}");
        var dst = CreateDir($"bk_{name}");

        foreach (var (relPath, content) in files)
        {
            var full = Path.Combine(src, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, content);
        }

        var backupEngine = CreateBackupEngine();
        return await backupEngine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0, IncludeMachineMetadata: true));
    }

    [Fact]
    public async Task FullRestore_PreservesStructureVerifiesAndLeavesBackupUntouched()
    {
        var backup = await CreateSampleBackupAsync("full", new()
        {
            ["a.txt"] = Encoding.UTF8.GetBytes("alpha"),
            [@"sub\b.txt"] = Encoding.UTF8.GetBytes("beta")
        });

        var target = CreateDir("restore_full");
        var restore = CreateRestoreEngine();
        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));

        Assert.Equal(RestoreSessionStatus.CompletedVerified, result.Report.Status);
        Assert.Equal(2, result.Report.Totals.RestoredVerifiedFiles);
        Assert.Equal(0, result.Report.Totals.FailedFiles);
        Assert.NotNull(result.ReportPath);
        Assert.True(File.Exists(result.ReportPath));

        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(target, rootFolder, "a.txt")));
        Assert.Equal("beta", await File.ReadAllTextAsync(Path.Combine(target, rootFolder, "sub", "b.txt")));
        // Backup copy remains untouched
        Assert.True(File.Exists(Path.Combine(backup.BackupRootPath, rootFolder, "a.txt")));
    }

    [Fact]
    public async Task SelectiveFolderAndFileRestore_WithPreview_RestoresOnlySelected()
    {
        var backup = await CreateSampleBackupAsync("selective", new()
        {
            [@"Docs\report.txt"] = Encoding.UTF8.GetBytes("report"),
            [@"Photos\img.bin"] = [1, 2, 3, 4],
            ["root.txt"] = Encoding.UTF8.GetBytes("root")
        });

        var rootId = backup.Manifest.SourceRoots[0].Id;
        var target = CreateDir("restore_selective");
        var selection = RestoreSelection.ForFolders([new RestoreFolderKey(rootId, "Docs")]);
        var request = new RestoreRequest(
            backup.BackupRootPath,
            target,
            selection,
            StructureMode: RestoreStructureMode.RelativeToTargetRoot,
            SafetyMarginBytes: 0);

        var restore = CreateRestoreEngine();
        var preview = await restore.PreviewRestoreAsync(request);
        Assert.Equal(1, preview.SelectedFiles);
        Assert.Equal(6, preview.TotalBytes);

        var result = await restore.ExecuteRestoreAsync(request);
        Assert.Equal(RestoreSessionStatus.CompletedVerified, result.Report.Status);
        Assert.True(File.Exists(Path.Combine(target, "Docs", "report.txt")));
        Assert.False(File.Exists(Path.Combine(target, "Photos", "img.bin")));
        Assert.False(File.Exists(Path.Combine(target, "root.txt")));
    }

    [Fact]
    public async Task MaliciousManifest_IsRejectedWithoutWritingFiles()
    {
        var bkDir = CreateDir("bk_malicious");
        var target = CreateDir("restore_malicious");
        var manifest = new BackupManifest
        {
            BackupId = "evil-001",
            CreatedUtc = DateTimeOffset.UtcNow,
            Status = BackupJobStatus.CompletedVerified,
            SourceRoots = [new SourceRootEntry("src-0", "Docs", @"C:\Docs", "src-0_Docs")],
            Totals = new BackupTotals(1, 1, 1, 0, 0, 0, 5),
            Files =
            [
                new BackupFileEntry(
                    "src-0",
                    @"..\..\escaped.txt",
                    5,
                    DateTimeOffset.UtcNow,
                    "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                    FileEntryStatus.Verified)
            ],
            SkippedEntries = [],
            AppVersion = "0.3.0"
        };

        await new JsonBackupProgressStore().SaveProgressAsync(bkDir, manifest);
        var restore = CreateRestoreEngine();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            restore.ExecuteRestoreAsync(new RestoreRequest(bkDir, target, RestoreSelection.All(), SafetyMarginBytes: 0)));

        Assert.False(File.Exists(Path.Combine(_tempRoot, "escaped.txt")));
    }

    [Fact]
    public async Task CorruptedBackupFile_FailsPreVerificationAndDoesNotWriteTarget()
    {
        var backup = await CreateSampleBackupAsync("corrupt", new()
        {
            ["important.txt"] = Encoding.UTF8.GetBytes("original intact data")
        });

        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        var backupFilePath = Path.Combine(backup.BackupRootPath, rootFolder, "important.txt");
        await File.WriteAllTextAsync(backupFilePath, "CORRUPTED DATA!!!!!!");

        var target = CreateDir("restore_corrupt");
        var restore = CreateRestoreEngine();
        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));

        Assert.Equal(RestoreSessionStatus.Failed, result.Report.Status);
        Assert.Equal(RestoreFileOutcome.SourceHashMismatch, result.Report.Files[0].Outcome);
        Assert.False(File.Exists(Path.Combine(target, rootFolder, "important.txt")));
    }

    [Fact]
    public async Task DestinationHashMismatchAfterWrite_DeletesPartAndNeverPromotes()
    {
        var backup = await CreateSampleBackupAsync("dest_mismatch", new()
        {
            ["data.txt"] = Encoding.UTF8.GetBytes("valid source data")
        });

        var expectedHash = backup.Manifest.Files[0].Sha256!;
        var target = CreateDir("restore_dest_mismatch");
        var corruptAfterWrite = new FlipOnPartHashProvider(new StreamingSha256Provider(), expectedHash);
        var restore = CreateRestoreEngine(hashProvider: corruptAfterWrite);

        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));

        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        var targetDir = Path.Combine(target, rootFolder);

        Assert.Equal(RestoreSessionStatus.Failed, result.Report.Status);
        Assert.Equal(RestoreFileOutcome.DestinationHashMismatch, result.Report.Files[0].Outcome);
        Assert.False(File.Exists(Path.Combine(targetDir, "data.txt")));
        Assert.Empty(Directory.Exists(targetDir) ? Directory.GetFiles(targetDir, "*.part") : []);
    }

    [Fact]
    public async Task ConflictPolicies_SkipRenameAndConfirmedOverwrite_WorkSafely()
    {
        var backup = await CreateSampleBackupAsync("conflicts", new()
        {
            ["note.txt"] = Encoding.UTF8.GetBytes("from backup")
        });

        var target = CreateDir("restore_conflicts");
        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        var existingPath = Path.Combine(target, rootFolder, "note.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(existingPath)!);
        await File.WriteAllTextAsync(existingPath, "existing user file");

        var restore = CreateRestoreEngine();

        // 1. Overwrite WITHOUT confirmation must throw and preserve existing file
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            restore.ExecuteRestoreAsync(new RestoreRequest(
                backup.BackupRootPath, target, RestoreSelection.All(),
                ConflictPolicy: RestoreConflictPolicy.Overwrite, ConfirmOverwrite: false, SafetyMarginBytes: 0)));
        Assert.Equal("existing user file", await File.ReadAllTextAsync(existingPath));

        // 2. Skip preserves existing file
        var skipResult = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(),
            ConflictPolicy: RestoreConflictPolicy.Skip, SafetyMarginBytes: 0));
        Assert.Equal(RestoreFileOutcome.SkippedConflict, skipResult.Report.Files[0].Outcome);
        Assert.Equal("existing user file", await File.ReadAllTextAsync(existingPath));

        // 3. RenameWithSuffix creates note (1).txt and preserves existing
        var renameResult = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(),
            ConflictPolicy: RestoreConflictPolicy.RenameWithSuffix, SafetyMarginBytes: 0));
        Assert.Equal(RestoreSessionStatus.CompletedVerified, renameResult.Report.Status);
        Assert.Equal("existing user file", await File.ReadAllTextAsync(existingPath));
        Assert.Equal("from backup", await File.ReadAllTextAsync(Path.Combine(target, rootFolder, "note (1).txt")));

        // 4. Overwrite WITH explicit confirmation replaces after verifying .part
        var overwriteResult = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(),
            ConflictPolicy: RestoreConflictPolicy.Overwrite, ConfirmOverwrite: true, SafetyMarginBytes: 0));
        Assert.Equal(RestoreSessionStatus.CompletedVerified, overwriteResult.Report.Status);
        Assert.Equal("from backup", await File.ReadAllTextAsync(existingPath));
    }

    [Fact]
    public async Task PartialRestore_WhenOneFileMissing_ReportsPartialStatus()
    {
        var backup = await CreateSampleBackupAsync("partial", new()
        {
            ["good.txt"] = Encoding.UTF8.GetBytes("good"),
            ["missing.txt"] = Encoding.UTF8.GetBytes("gone")
        });

        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        File.Delete(Path.Combine(backup.BackupRootPath, rootFolder, "missing.txt"));

        var target = CreateDir("restore_partial");
        var restore = CreateRestoreEngine();
        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));

        Assert.Equal(RestoreSessionStatus.Partial, result.Report.Status);
        Assert.Equal(1, result.Report.Totals.RestoredVerifiedFiles);
        Assert.Equal(1, result.Report.Totals.FailedFiles);
        Assert.Contains(result.Report.Files, f => f.RelativePath == "good.txt" && f.Outcome == RestoreFileOutcome.RestoredVerified);
        Assert.Contains(result.Report.Files, f => f.RelativePath == "missing.txt" && f.Outcome == RestoreFileOutcome.SourceMissing);
    }

    [Fact]
    public async Task EmptyAndLargeFiles_RestoreWithBoundedBuffer()
    {
        var largeBytes = new byte[4 * 1024 * 1024];
        new Random(99).NextBytes(largeBytes);

        var backup = await CreateSampleBackupAsync("sizes", new()
        {
            ["empty.bin"] = [],
            ["large.bin"] = largeBytes
        });

        var target = CreateDir("restore_sizes");
        var restore = CreateRestoreEngine();
        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), BufferSizeBytes: 64 * 1024, SafetyMarginBytes: 0));

        Assert.Equal(RestoreSessionStatus.CompletedVerified, result.Report.Status);
        Assert.Equal(2, result.Report.Totals.RestoredVerifiedFiles);
        Assert.Equal(largeBytes.LongLength, result.Report.Totals.TotalBytesRestored);

        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        Assert.Empty(await File.ReadAllBytesAsync(Path.Combine(target, rootFolder, "empty.bin")));
        Assert.Equal(largeBytes, await File.ReadAllBytesAsync(Path.Combine(target, rootFolder, "large.bin")));
    }

    [Fact]
    public async Task Cancellation_RecordsCancelledReportWithoutFalseSuccess()
    {
        var backup = await CreateSampleBackupAsync("cancel", new()
        {
            ["a.txt"] = Encoding.UTF8.GetBytes("a"),
            ["b.txt"] = Encoding.UTF8.GetBytes("b")
        });

        var target = CreateDir("restore_cancel");
        using var cts = new CancellationTokenSource();
        var spyStore = new CancelAfterFirstSaveProgressStore(new JsonRestoreProgressStore(), cts);
        var restore = CreateRestoreEngine(restoreProgressStore: spyStore);

        var result = await restore.ExecuteRestoreAsync(
            new RestoreRequest(backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0),
            cancellationToken: cts.Token);

        Assert.Equal(RestoreSessionStatus.Cancelled, result.Report.Status);
        Assert.NotEqual(RestoreSessionStatus.CompletedVerified, result.Report.Status);
    }

    [Fact]
    public async Task SourceAndDestinationDisconnection_AreReportedAccurately()
    {
        var backup = await CreateSampleBackupAsync("disc", new()
        {
            ["a.txt"] = Encoding.UTF8.GetBytes("a")
        });

        var target = CreateDir("restore_disc");

        // Source disappears during restore loop
        var srcDisc = new SelectiveDisconnectingInspector(backup.BackupRootPath, disconnectOnCheck: 2);
        var srcResult = await CreateRestoreEngine(storageInspector: srcDisc).ExecuteRestoreAsync(
            new RestoreRequest(backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));
        Assert.Equal(RestoreSessionStatus.SourceDisconnected, srcResult.Report.Status);

        // Destination disappears before first file copy (InspectDestination runs pre-flight, IsDestinationAvailable runs inside loop)
        var dstDisc = new SelectiveDisconnectingInspector(target, disconnectOnCheck: 1);
        var dstResult = await CreateRestoreEngine(storageInspector: dstDisc).ExecuteRestoreAsync(
            new RestoreRequest(backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));
        Assert.Equal(RestoreSessionStatus.DestinationDisconnected, dstResult.Report.Status);
    }

    [Fact]
    public async Task ReparsePointInTargetChain_IsRejected()
    {
        var backup = await CreateSampleBackupAsync("reparse", new()
        {
            [@"sub\file.txt"] = Encoding.UTF8.GetBytes("safe")
        });

        var target = CreateDir("restore_reparse");
        var rootFolder = backup.Manifest.SourceRoots[0].RelativeRoot;
        var reparseSubDir = Path.Combine(target, rootFolder, "sub");
        Directory.CreateDirectory(reparseSubDir);

        var fakeFs = new SimulatedReparseFs(new WindowsFileSystem(), reparseSubDir);
        var restore = CreateRestoreEngine(fileSystem: fakeFs);
        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(), SafetyMarginBytes: 0));

        Assert.Equal(RestoreSessionStatus.Failed, result.Report.Status);
        Assert.Equal(RestoreFileOutcome.RejectedReparsePoint, result.Report.Files[0].Outcome);
        Assert.False(File.Exists(Path.Combine(reparseSubDir, "file.txt")));
    }

    [Fact]
    public async Task IncrementalRestoreProgress_PersistsInProgressAndFinalReports()
    {
        var backup = await CreateSampleBackupAsync("progress", new()
        {
            ["f1.txt"] = Encoding.UTF8.GetBytes("1"),
            ["f2.txt"] = Encoding.UTF8.GetBytes("2"),
            ["f3.txt"] = Encoding.UTF8.GetBytes("3")
        });

        var target = CreateDir("restore_progress");
        var spyStore = new SpyRestoreProgressStore(new JsonRestoreProgressStore());
        var restore = CreateRestoreEngine(restoreProgressStore: spyStore);

        var result = await restore.ExecuteRestoreAsync(new RestoreRequest(
            backup.BackupRootPath, target, RestoreSelection.All(),
            ProgressPersistIntervalFiles: 1, SafetyMarginBytes: 0));

        Assert.True(spyStore.SaveCount >= 4); // initial + per file + final
        Assert.Contains(spyStore.ObservedStatuses, s => s == RestoreSessionStatus.InProgress);
        Assert.Equal(RestoreSessionStatus.CompletedVerified, result.Report.Status);
    }

    [Fact]
    public async Task TargetInsideBackupDirectory_IsBlocked()
    {
        var backup = await CreateSampleBackupAsync("nested_target", new()
        {
            ["a.txt"] = Encoding.UTF8.GetBytes("a")
        });

        var nestedTarget = Path.Combine(backup.BackupRootPath, "restored_inside");
        Directory.CreateDirectory(nestedTarget);
        var restore = CreateRestoreEngine();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            restore.ExecuteRestoreAsync(new RestoreRequest(
                backup.BackupRootPath, nestedTarget, RestoreSelection.All(), SafetyMarginBytes: 0)));
    }

    [Fact]
    public async Task DiscoveryAndHistory_DetectsCompletedCorruptedDuplicateAndDisconnected()
    {
        var scanRoot = CreateDir("discovery_root");
        var catalogPath = Path.Combine(_tempRoot, "history", "catalog.json");

        // 1. Valid completed backup
        var validDir = Path.Combine(scanRoot, "bk_valid");
        var srcDir = CreateDir("disc_src");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "x.txt"), "hello");
        var bk1 = await CreateBackupEngine().ExecuteBackupAsync(new BackupRequest(
            [srcDir], scanRoot, CustomBackupFolderName: "bk_valid", SafetyMarginBytes: 0, IncludeMachineMetadata: true));

        // 2. Duplicate backup copy (same BackupId)
        var dupDir = Path.Combine(scanRoot, "bk_duplicate");
        Directory.CreateDirectory(dupDir);
        await File.WriteAllTextAsync(Path.Combine(dupDir, "manifest.json"), await File.ReadAllTextAsync(bk1.ManifestPath));

        // 3. Corrupted/malformed manifest
        var corruptDir = Path.Combine(scanRoot, "bk_corrupt");
        Directory.CreateDirectory(corruptDir);
        await File.WriteAllTextAsync(Path.Combine(corruptDir, "manifest.json"), "{ this is not valid json !!!");

        // 4. Unsupported schema manifest
        var badSchemaDir = Path.Combine(scanRoot, "bk_schema");
        Directory.CreateDirectory(badSchemaDir);
        await File.WriteAllTextAsync(Path.Combine(badSchemaDir, "manifest.json"), "{\"schemaVersion\":\"99.0\",\"backupId\":\"old\"}");

        // 5. Incomplete (InProgress) manifest
        var incompleteDir = Path.Combine(scanRoot, "bk_incomplete");
        await new JsonBackupProgressStore().SaveProgressAsync(incompleteDir, bk1.Manifest with
        {
            BackupId = "bk-incomplete-001",
            Status = BackupJobStatus.InProgress,
            CompletedUtc = null
        });

        // 6. Cancelled manifest
        var cancelledDir = Path.Combine(scanRoot, "bk_cancelled");
        await new JsonBackupProgressStore().SaveProgressAsync(cancelledDir, bk1.Manifest with
        {
            BackupId = "bk-cancelled-001",
            Status = BackupJobStatus.Cancelled
        });

        var catalogStore = new JsonBackupCatalogStore(catalogPath);
        var discovery = new BackupSessionDiscoveryService(
            new WindowsFileSystem(),
            new WindowsStorageInspector(),
            new FakeRemovableDrives([]),
            catalogStore);

        var firstScan = await discovery.RescanAndMergeHistoryAsync([scanRoot], includeRemovableDrives: false);
        Assert.Equal(6, firstScan.Sessions.Count);
        Assert.Single(firstScan.DuplicateBackupIds);
        Assert.Contains(firstScan.Sessions, s => s.BackupRootPath == validDir && s.State == DiscoveredBackupState.ValidCompleted && s.IsDuplicateId);
        Assert.Contains(firstScan.Sessions, s => s.BackupRootPath == corruptDir && s.State == DiscoveredBackupState.CorruptedManifest);
        Assert.Contains(firstScan.Sessions, s => s.BackupRootPath == badSchemaDir && s.State == DiscoveredBackupState.UnsupportedSchema);
        Assert.Contains(firstScan.Sessions, s => s.BackupRootPath == incompleteDir && s.State == DiscoveredBackupState.ValidIncomplete);
        Assert.Contains(firstScan.Sessions, s => s.BackupRootPath == cancelledDir && s.State == DiscoveredBackupState.ValidCancelled);

        // Search history by BackupId
        var found = await discovery.SearchHistoryAsync(new BackupHistoryQuery(SearchText: bk1.Manifest.BackupId));
        Assert.Equal(2, found.Count);

        // Simulate removable drive disconnect: remove dupDir and rescan -> marked Unavailable in history, not deleted
        Directory.Delete(dupDir, recursive: true);
        var secondScan = await discovery.RescanAndMergeHistoryAsync([scanRoot], includeRemovableDrives: false);
        var dupAfter = secondScan.Sessions.Single(s => s.BackupRootPath == dupDir);
        Assert.False(dupAfter.IsAvailable);
        Assert.Equal(DiscoveredBackupState.Unavailable, dupAfter.State);
    }

    private sealed class FlipOnPartHashProvider(IHashProvider inner, string expectedHash) : IHashProvider
    {
        public Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken = default) =>
            inner.ComputeSha256Async(stream, cancellationToken);

        public Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            if (filePath.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(expectedHash[0] == '0'
                    ? "f" + expectedHash[1..]
                    : "0" + expectedHash[1..]);
            }

            return inner.ComputeFileSha256Async(filePath, cancellationToken);
        }
    }

    private sealed class CancelAfterFirstSaveProgressStore(IRestoreProgressStore inner, CancellationTokenSource cts) : IRestoreProgressStore
    {
        public async Task SaveReportAsync(string reportDirectory, RestoreSessionReport report, CancellationToken cancellationToken = default)
        {
            await inner.SaveReportAsync(reportDirectory, report, cancellationToken);
            cts.Cancel();
        }

        public Task<RestoreSessionReport?> LoadReportAsync(string reportDirectory, CancellationToken cancellationToken = default) =>
            inner.LoadReportAsync(reportDirectory, cancellationToken);
    }

    private sealed class SpyRestoreProgressStore(IRestoreProgressStore inner) : IRestoreProgressStore
    {
        public int SaveCount { get; private set; }
        public List<RestoreSessionStatus> ObservedStatuses { get; } = [];

        public Task SaveReportAsync(string reportDirectory, RestoreSessionReport report, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            ObservedStatuses.Add(report.Status);
            return inner.SaveReportAsync(reportDirectory, report, cancellationToken);
        }

        public Task<RestoreSessionReport?> LoadReportAsync(string reportDirectory, CancellationToken cancellationToken = default) =>
            inner.LoadReportAsync(reportDirectory, cancellationToken);
    }

    private sealed class SelectiveDisconnectingInspector(string watchedPath, int disconnectOnCheck) : IStorageInspector
    {
        private readonly WindowsStorageInspector _inner = new();
        private int _watchChecks;

        public bool IsDestinationAvailable(string destinationPath)
        {
            if (string.Equals(
                    Path.GetFullPath(destinationPath).TrimEnd('\\'),
                    Path.GetFullPath(watchedPath).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
            {
                _watchChecks++;
                if (_watchChecks >= disconnectOnCheck)
                {
                    return false;
                }
            }

            return _inner.IsDestinationAvailable(destinationPath);
        }

        public DestinationHealth InspectDestination(string destinationPath) => _inner.InspectDestination(destinationPath);
    }

    private sealed class SimulatedReparseFs(IFileSystem inner, string reparsePath) : IFileSystem
    {
        public bool IsReparsePoint(string path) =>
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(reparsePath), StringComparison.OrdinalIgnoreCase) ||
            inner.IsReparsePoint(path);

        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public FileSnapshot GetFileSnapshot(string path) => inner.GetFileSnapshot(path);
        public IEnumerable<string> EnumerateFiles(string directoryPath) => inner.EnumerateFiles(directoryPath);
        public IEnumerable<string> EnumerateDirectories(string directoryPath) => inner.EnumerateDirectories(directoryPath);
        public void CreateDirectory(string directoryPath) => inner.CreateDirectory(directoryPath);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public Stream OpenWriteNew(string path) => inner.OpenWriteNew(path);
        public void MoveAtomic(string sourcePath, string destinationPath, bool overwrite = false) => inner.MoveAtomic(sourcePath, destinationPath, overwrite);
        public void SetLastWriteTimeUtc(string path, DateTimeOffset lastWriteUtc) => inner.SetLastWriteTimeUtc(path, lastWriteUtc);
    }

    private sealed class FakeRemovableDrives(IReadOnlyList<string> roots) : IRemovableDriveProvider
    {
        public IReadOnlyList<string> GetReadyRemovableDriveRoots() => roots;
    }
}
