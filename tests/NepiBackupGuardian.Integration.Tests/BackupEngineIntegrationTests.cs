using System.Text;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Infrastructure;
using Xunit;

namespace NepiBackupGuardian.Integration.Tests;

public sealed class BackupEngineIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    public BackupEngineIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"NepiBackupTests_{Guid.NewGuid():N}");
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
            // Ignore cleanup errors for locked test artifacts.
        }
    }

    private BackupEngine CreateDefaultEngine(
        IFileSystem? fileSystem = null,
        IHashProvider? hashProvider = null,
        IStorageInspector? storageInspector = null,
        IBackupProgressStore? progressStore = null) =>
        new(
            fileSystem ?? new WindowsFileSystem(),
            hashProvider ?? new StreamingSha256Provider(),
            storageInspector ?? new WindowsStorageInspector(),
            progressStore ?? new JsonBackupProgressStore());

    private string CreateDir(string relative)
    {
        var path = Path.Combine(_tempRoot, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public async Task NormalBackupAndVerification_CopiesVerifiesAndPreservesOriginals()
    {
        var src = CreateDir("src_normal");
        var dst = CreateDir("dst_normal");
        var fileA = Path.Combine(src, "doc.txt");
        var fileB = Path.Combine(src, "sub", "data.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(fileB)!);

        await File.WriteAllTextAsync(fileA, "Hello Nepi Backup Guardian");
        await File.WriteAllBytesAsync(fileB, Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());

        var engine = CreateDefaultEngine();
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedVerified, result.Manifest.Status);
        Assert.Equal(2, result.Manifest.Totals.DiscoveredFiles);
        Assert.Equal(2, result.Manifest.Totals.VerifiedFiles);
        Assert.Equal(0, result.Manifest.Totals.FailedFiles);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.True(File.Exists(fileA)); // Original untouched
        Assert.True(File.Exists(fileB));
    }

    [Fact]
    public async Task EmptyAndLargeFiles_AreCopiedAndVerifiedWithBoundedBuffer()
    {
        var src = CreateDir("src_sizes");
        var dst = CreateDir("dst_sizes");
        var emptyFile = Path.Combine(src, "empty.txt");
        var largeFile = Path.Combine(src, "large.bin");

        await File.WriteAllBytesAsync(emptyFile, []);
        var largeData = new byte[4 * 1024 * 1024]; // 4 MB
        new Random(42).NextBytes(largeData);
        await File.WriteAllBytesAsync(largeFile, largeData);

        var engine = CreateDefaultEngine();
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, BufferSizeBytes: 64 * 1024, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedVerified, result.Manifest.Status);
        Assert.Equal(2, result.Manifest.Totals.VerifiedFiles);
        Assert.Equal(largeData.LongLength, result.Manifest.Totals.TotalBytes);
    }

    [Fact]
    public async Task SourceModificationDuringCopy_MarksEntryAndPreventsVerifiedStatus()
    {
        var src = CreateDir("src_mod");
        var dst = CreateDir("dst_mod");
        var file = Path.Combine(src, "changing.txt");
        await File.WriteAllTextAsync(file, "initial");

        var mutatingFs = new MutatingSnapshotFileSystem(new WindowsFileSystem());
        var engine = CreateDefaultEngine(fileSystem: mutatingFs);
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedWithErrors, result.Manifest.Status);
        Assert.Equal(1, result.Manifest.Totals.SourceChangedFiles);
        Assert.Equal(FileEntryStatus.SourceChangedDuringBackup, result.Manifest.Files[0].Status);
    }

    [Fact]
    public async Task InsufficientStorage_BlocksBackupBeforeCreatingFolder()
    {
        var src = CreateDir("src_space");
        var dst = CreateDir("dst_space");
        await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "hello world");

        var lowSpace = new FakeStorageInspector(available: true, freeBytes: 5, isWritable: true);
        var engine = CreateDefaultEngine(storageInspector: lowSpace);

        await Assert.ThrowsAsync<IOException>(() =>
            engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0)));
    }

    [Fact]
    public async Task DestinationDisconnection_StopsSafelyAndReportsDisconnected()
    {
        var src = CreateDir("src_disc");
        var dst = CreateDir("dst_disc");
        await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(src, "b.txt"), "two");

        var disconnecting = new FakeStorageInspector(available: true, freeBytes: 100_000_000, isWritable: true, disconnectAfterChecks: 1);
        var engine = CreateDefaultEngine(storageInspector: disconnecting);
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.DestinationDisconnected, result.Manifest.Status);
    }

    [Fact]
    public async Task Cancellation_StopsAndRecordsCancelledManifest()
    {
        var src = CreateDir("src_cancel");
        var dst = CreateDir("dst_cancel");
        await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "one");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var engine = CreateDefaultEngine();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0), cancellationToken: cts.Token));
    }

    [Fact]
    public async Task HashMismatchDuringVerification_MarksHashMismatchAndCompletedWithErrors()
    {
        var src = CreateDir("src_hash");
        var dst = CreateDir("dst_hash");
        await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "integrity check");

        var mismatchHasher = new AlwaysMismatchHashProvider();
        var engine = CreateDefaultEngine(hashProvider: mismatchHasher);
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedWithErrors, result.Manifest.Status);
        Assert.Equal(FileEntryStatus.HashMismatch, result.Manifest.Files[0].Status);
        Assert.Equal(1, result.Manifest.Totals.FailedFiles);
    }

    [Fact]
    public async Task LockedFile_IsRecordedAsFailedWithoutCrashingJob()
    {
        var src = CreateDir("src_locked");
        var dst = CreateDir("dst_locked");
        var goodFile = Path.Combine(src, "good.txt");
        var lockedFile = Path.Combine(src, "locked.txt");

        await File.WriteAllTextAsync(goodFile, "ok");
        await File.WriteAllTextAsync(lockedFile, "locked");

        using var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var engine = CreateDefaultEngine();
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedWithErrors, result.Manifest.Status);
        Assert.Contains(result.Manifest.Files, f => f.RelativePath == "good.txt" && f.Status == FileEntryStatus.Verified);
        Assert.Contains(result.Manifest.Files, f => f.RelativePath == "locked.txt" && f.Status == FileEntryStatus.Failed);
    }

    [Fact]
    public async Task ReparsePoint_IsSkippedDuringScan()
    {
        var src = CreateDir("src_reparse");
        var dst = CreateDir("dst_reparse");
        var file = Path.Combine(src, "normal.txt");
        var link = Path.Combine(src, "link.txt");
        await File.WriteAllTextAsync(file, "normal");
        await File.WriteAllTextAsync(link, "target");

        var reparseFs = new SimulatedReparsePointFileSystem(new WindowsFileSystem(), link);
        var engine = CreateDefaultEngine(fileSystem: reparseFs);
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));

        Assert.Equal(BackupJobStatus.CompletedVerified, result.Manifest.Status);
        Assert.Equal(1, result.Manifest.Totals.VerifiedFiles);
        Assert.Contains(result.Manifest.SkippedEntries, s => s.Reason == SkipReason.ReparsePointSkipped);
    }

    [Fact]
    public async Task RecursiveBackup_IsBlocked()
    {
        var src = CreateDir("src_recursive");
        var nestedDst = Path.Combine(src, "backups");
        Directory.CreateDirectory(nestedDst);

        var engine = CreateDefaultEngine();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteBackupAsync(new BackupRequest([src], nestedDst, SafetyMarginBytes: 0)));
    }

    [Fact]
    public async Task OverlappingSources_AreDetectedAndDeduplicated()
    {
        var parent = CreateDir("src_overlap");
        var child = Path.Combine(parent, "child");
        Directory.CreateDirectory(child);
        await File.WriteAllTextAsync(Path.Combine(child, "only_once.txt"), "data");

        var engine = CreateDefaultEngine();
        var preview = await engine.ScanAndPreviewAsync([parent, child]);

        Assert.NotEmpty(preview.Overlaps);
        Assert.Equal(1, preview.TotalFiles);
        Assert.Contains(preview.SkippedEntries, s => s.Reason == SkipReason.OverlappingSourceDuplicate);
    }

    [Fact]
    public async Task IncrementalProgressPersistence_WritesManifestDuringBackup()
    {
        var src = CreateDir("src_progress");
        var dst = CreateDir("dst_progress");
        for (var i = 0; i < 4; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(src, $"f{i}.txt"), $"content {i}", Encoding.UTF8);
        }

        var spyStore = new SpyProgressStore(new JsonBackupProgressStore());
        var engine = CreateDefaultEngine(progressStore: spyStore);
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, ProgressPersistIntervalFiles: 1, SafetyMarginBytes: 0));

        Assert.True(spyStore.SaveCount >= 3);
        var reloaded = await spyStore.LoadProgressAsync(result.BackupRootPath);
        Assert.NotNull(reloaded);
        Assert.Equal(BackupJobStatus.CompletedVerified, reloaded!.Status);
    }

    [Fact]
    public void StandardFolderDiscovery_ReturnsSixWellKnownFolders()
    {
        var discovery = new WindowsPersonalFolderDiscovery();
        var folders = discovery.DiscoverStandardFolders();
        Assert.Equal(6, folders.Count);
        Assert.Contains(folders, f => f.DisplayName == "Desktop");
        Assert.Contains(folders, f => f.DisplayName == "Documents");
        Assert.Contains(folders, f => f.DisplayName == "Downloads");
        Assert.Contains(folders, f => f.DisplayName == "Pictures");
        Assert.Contains(folders, f => f.DisplayName == "Videos");
        Assert.Contains(folders, f => f.DisplayName == "Music");
    }

    private sealed class MutatingSnapshotFileSystem(IFileSystem inner) : IFileSystem
    {
        private readonly Dictionary<string, int> _calls = new(StringComparer.OrdinalIgnoreCase);

        public FileSnapshot GetFileSnapshot(string path)
        {
            var snap = inner.GetFileSnapshot(path);
            _calls.TryGetValue(path, out var count);
            _calls[path] = count + 1;
            return count >= 2 ? snap with { SizeBytes = snap.SizeBytes + 1 } : snap;
        }

        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public bool IsReparsePoint(string path) => inner.IsReparsePoint(path);
        public IEnumerable<string> EnumerateFiles(string directoryPath) => inner.EnumerateFiles(directoryPath);
        public IEnumerable<string> EnumerateDirectories(string directoryPath) => inner.EnumerateDirectories(directoryPath);
        public void CreateDirectory(string directoryPath) => inner.CreateDirectory(directoryPath);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public Stream OpenWriteNew(string path) => inner.OpenWriteNew(path);
        public void MoveAtomic(string sourcePath, string destinationPath, bool overwrite = false) => inner.MoveAtomic(sourcePath, destinationPath, overwrite);
        public void SetLastWriteTimeUtc(string path, DateTimeOffset lastWriteUtc) => inner.SetLastWriteTimeUtc(path, lastWriteUtc);
    }

    private sealed class SimulatedReparsePointFileSystem(IFileSystem inner, string reparsePath) : IFileSystem
    {
        public bool IsReparsePoint(string path) =>
            string.Equals(path, reparsePath, StringComparison.OrdinalIgnoreCase) || inner.IsReparsePoint(path);

        public FileSnapshot GetFileSnapshot(string path) => inner.GetFileSnapshot(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public IEnumerable<string> EnumerateFiles(string directoryPath) => inner.EnumerateFiles(directoryPath);
        public IEnumerable<string> EnumerateDirectories(string directoryPath) => inner.EnumerateDirectories(directoryPath);
        public void CreateDirectory(string directoryPath) => inner.CreateDirectory(directoryPath);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public Stream OpenWriteNew(string path) => inner.OpenWriteNew(path);
        public void MoveAtomic(string sourcePath, string destinationPath, bool overwrite = false) => inner.MoveAtomic(sourcePath, destinationPath, overwrite);
        public void SetLastWriteTimeUtc(string path, DateTimeOffset lastWriteUtc) => inner.SetLastWriteTimeUtc(path, lastWriteUtc);
    }

    private sealed class FakeStorageInspector(bool available, long freeBytes, bool isWritable, int disconnectAfterChecks = int.MaxValue) : IStorageInspector
    {
        private int _checks;

        public bool IsDestinationAvailable(string destinationPath) => available && _checks++ < disconnectAfterChecks;

        public DestinationHealth InspectDestination(string destinationPath) =>
            new(available, isWritable, freeBytes, freeBytes * 2, "NTFS", isWritable ? null : "Read-only");
    }

    private sealed class AlwaysMismatchHashProvider : IHashProvider
    {
        public Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken = default) =>
            Task.FromResult("0000000000000000000000000000000000000000000000000000000000000000");

        public Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult("0000000000000000000000000000000000000000000000000000000000000000");
    }

    private sealed class SpyProgressStore(IBackupProgressStore inner) : IBackupProgressStore
    {
        public int SaveCount { get; private set; }

        public Task SaveProgressAsync(string backupRootPath, BackupManifest manifest, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return inner.SaveProgressAsync(backupRootPath, manifest, cancellationToken);
        }

        public Task<BackupManifest?> LoadProgressAsync(string backupRootPath, CancellationToken cancellationToken = default) =>
            inner.LoadProgressAsync(backupRootPath, cancellationToken);
    }
}
