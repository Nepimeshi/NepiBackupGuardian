using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;
using NepiBackupGuardian.Infrastructure;
using Xunit;

namespace NepiBackupGuardian.Integration.Tests;

public sealed class Fat32AndDriveLetterIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    public Fat32AndDriveLetterIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"NepiRcTests_{Guid.NewGuid():N}");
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
            // Ignore cleanup errors.
        }
    }

    private string CreateDir(string name)
    {
        var path = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public async Task BackupEngine_BlocksOneByteAboveFat32Limit_AndAllowsDeselection()
    {
        var src = CreateDir("src_fat32");
        var dst = CreateDir("dst_fat32");
        var hugeFile = Path.Combine(src, "huge_iso.img");
        var smallFile = Path.Combine(src, "notes.txt");
        await File.WriteAllTextAsync(hugeFile, "placeholder"); // actual size overridden in test FS adapter
        await File.WriteAllTextAsync(smallFile, "small file");

        var fat32Inspector = new FixedFormatStorageInspector("FAT32", 50_000_000_000L);
        var overrideFs = new FileSizeOverrideFileSystem(new WindowsFileSystem(), hugeFile, (long)uint.MaxValue + 1L);
        var engine = new BackupEngine(overrideFs, new StreamingSha256Provider(), fat32Inspector, new JsonBackupProgressStore());

        // 1. Without exclusion -> HARD preflight failure with typed Fat32FileSizeLimitException
        var ex = await Assert.ThrowsAsync<Fat32FileSizeLimitException>(() =>
            engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0)));

        Assert.Single(ex.OversizedFiles);
        Assert.Equal("huge_iso.img", ex.OversizedFiles[0].RelativePath);
        Assert.Equal((long)uint.MaxValue + 1L, ex.OversizedFiles[0].SizeBytes);

        // 2. With oversized file deselected -> succeeds and records UserExcluded
        var result = await engine.ExecuteBackupAsync(new BackupRequest(
            [src], dst, SafetyMarginBytes: 0, ExcludedFilePaths: [hugeFile]));

        Assert.Equal(BackupJobStatus.CompletedVerified, result.Manifest.Status);
        Assert.Equal(1, result.Manifest.Totals.VerifiedFiles);
        Assert.Contains(result.Manifest.SkippedEntries, s => s.Reason == SkipReason.UserExcluded && s.OriginalPath == hugeFile);
    }

    [Fact]
    public async Task BackupEngine_AllowsExactFat32Limit_InPreflight()
    {
        var src = CreateDir("src_fat32_exact");
        var dst = CreateDir("dst_fat32_exact");
        var exactFile = Path.Combine(src, "exact_max.img");
        await File.WriteAllTextAsync(exactFile, "ok");

        var fat32Inspector = new FixedFormatStorageInspector("FAT32", 50_000_000_000L);
        var overrideFs = new FileSizeOverrideFileSystem(new WindowsFileSystem(), exactFile, uint.MaxValue);
        var engine = new BackupEngine(overrideFs, new StreamingSha256Provider(), fat32Inspector, new JsonBackupProgressStore());

        // Should NOT throw Fat32FileSizeLimitException at exactly uint.MaxValue (4,294,967,295 bytes)
        var result = await engine.ExecuteBackupAsync(new BackupRequest([src], dst, SafetyMarginBytes: 0));
        Assert.Equal(BackupJobStatus.CompletedVerified, result.Manifest.Status);
    }

    [Fact]
    public async Task Discovery_RelinksDriveLetterChange_WhenVolumeGuidMatches()
    {
        const string backupId = "bk-relink-001";
        const string guid = @"\\?\Volume{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}\";

        var oldRoot = CreateDir("drive_old");
        var newRoot = CreateDir("drive_new");
        var catalogPath = Path.Combine(_tempRoot, "cat_relink.json");
        var catalog = new JsonBackupCatalogStore(catalogPath);

        var oldBk = Path.Combine(oldRoot, "NepiBackup_1");
        var newBk = Path.Combine(newRoot, "NepiBackup_1");
        await WriteMinimalValidManifestAsync(oldBk, backupId);

        var volMap = new Dictionary<string, VolumeIdentity>(StringComparer.OrdinalIgnoreCase)
        {
            [oldBk] = new(guid, "1234ABCD", "FAT32"),
            [newBk] = new(guid, "1234ABCD", "FAT32")
        };

        var discovery = new BackupSessionDiscoveryService(
            new WindowsFileSystem(), new WindowsStorageInspector(), new EmptyRemovableDrives(), catalog, new MapVolumeProvider(volMap));

        // Initial discovery on old drive letter
        var first = await discovery.RescanAndMergeHistoryAsync([oldRoot], includeRemovableDrives: false);
        Assert.Single(first.Sessions);
        Assert.Equal(oldBk, first.Sessions[0].BackupRootPath);

        // Simulate drive letter change: remove old path, place manifest at new path on same volume GUID
        Directory.Delete(oldBk, true);
        await WriteMinimalValidManifestAsync(newBk, backupId);

        var second = await discovery.RescanAndMergeHistoryAsync([newRoot], includeRemovableDrives: false);
        Assert.Single(second.Sessions);
        Assert.Empty(second.DuplicateBackupIds);
        Assert.Equal(newBk, second.Sessions[0].BackupRootPath);
        Assert.True(second.Sessions[0].IsAvailable);
        Assert.False(second.Sessions[0].IsDuplicateId);
    }

    [Fact]
    public async Task Discovery_PreservesBothAsDuplicates_WhenCopiedToDifferentVolume()
    {
        const string backupId = "bk-dup-001";
        var rootA = CreateDir("vol_a");
        var rootB = CreateDir("vol_b");
        var bkA = Path.Combine(rootA, "NepiBackup_Copy");
        var bkB = Path.Combine(rootB, "NepiBackup_Copy");
        await WriteMinimalValidManifestAsync(bkA, backupId);
        await WriteMinimalValidManifestAsync(bkB, backupId);

        var volMap = new Dictionary<string, VolumeIdentity>(StringComparer.OrdinalIgnoreCase)
        {
            [bkA] = new(@"\\?\Volume{11111111-1111-1111-1111-111111111111}\", "AAAA1111", "NTFS"),
            [bkB] = new(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", "BBBB2222", "exFAT")
        };

        var catalog = new JsonBackupCatalogStore(Path.Combine(_tempRoot, "cat_dup.json"));
        var discovery = new BackupSessionDiscoveryService(
            new WindowsFileSystem(), new WindowsStorageInspector(), new EmptyRemovableDrives(), catalog, new MapVolumeProvider(volMap));

        await discovery.RescanAndMergeHistoryAsync([rootA], includeRemovableDrives: false);
        Directory.Delete(rootA, true); // Even if volume A is disconnected, volume B is a DIFFERENT volume -> never merge!

        var res = await discovery.RescanAndMergeHistoryAsync([rootB], includeRemovableDrives: false);
        Assert.Equal(2, res.Sessions.Count);
        Assert.Single(res.DuplicateBackupIds);
        Assert.All(res.Sessions, s => Assert.True(s.IsDuplicateId));
    }

    [Fact]
    public async Task Discovery_DoesNotMerge_WhenVolumeIdentityIsAmbiguousOrMissing()
    {
        const string backupId = "bk-ambig-001";
        var rootA = CreateDir("ambig_a");
        var rootB = CreateDir("ambig_b");
        var bkA = Path.Combine(rootA, "NepiBackup_Ambig");
        var bkB = Path.Combine(rootB, "NepiBackup_Ambig");
        await WriteMinimalValidManifestAsync(bkA, backupId);

        var catalog = new JsonBackupCatalogStore(Path.Combine(_tempRoot, "cat_ambig.json"));
        // No volume identities available (all null)
        var discovery = new BackupSessionDiscoveryService(
            new WindowsFileSystem(), new WindowsStorageInspector(), new EmptyRemovableDrives(), catalog, new MapVolumeProvider([]));

        await discovery.RescanAndMergeHistoryAsync([rootA], includeRemovableDrives: false);
        Directory.Delete(bkA, true);
        await WriteMinimalValidManifestAsync(bkB, backupId);

        var res = await discovery.RescanAndMergeHistoryAsync([rootB], includeRemovableDrives: false);
        Assert.Equal(2, res.Sessions.Count);
        Assert.Single(res.DuplicateBackupIds);
        Assert.Contains(res.Sessions, s => s.BackupRootPath == bkA && !s.IsAvailable);
        Assert.Contains(res.Sessions, s => s.BackupRootPath == bkB && s.IsAvailable);
    }

    [Fact]
    public async Task Discovery_DoesNotMerge_WhenMultipleUnavailableEntriesShareSameBackupIdAndGuid()
    {
        const string backupId = "bk-multi-ambig";
        const string guid = @"\\?\Volume{99999999-9999-9999-9999-999999999999}\";
        var rootOld = CreateDir("multi_old");
        var rootNew = CreateDir("multi_new");
        var old1 = Path.Combine(rootOld, "old_copy_1");
        var old2 = Path.Combine(rootOld, "old_copy_2");
        var newBk = Path.Combine(rootNew, "new_copy");
        await WriteMinimalValidManifestAsync(old1, backupId);
        await WriteMinimalValidManifestAsync(old2, backupId);

        var volMap = new Dictionary<string, VolumeIdentity>(StringComparer.OrdinalIgnoreCase)
        {
            [old1] = new(guid, "9999AAAA", "NTFS"),
            [old2] = new(guid, "9999AAAA", "NTFS"),
            [newBk] = new(guid, "9999AAAA", "NTFS")
        };

        var catalog = new JsonBackupCatalogStore(Path.Combine(_tempRoot, "cat_multi_ambig.json"));
        var discovery = new BackupSessionDiscoveryService(
            new WindowsFileSystem(), new WindowsStorageInspector(), new EmptyRemovableDrives(), catalog, new MapVolumeProvider(volMap));

        await discovery.RescanAndMergeHistoryAsync([rootOld], includeRemovableDrives: false);
        Directory.Delete(rootOld, true);
        await WriteMinimalValidManifestAsync(newBk, backupId);

        var res = await discovery.RescanAndMergeHistoryAsync([rootNew], includeRemovableDrives: false);
        Assert.Equal(3, res.Sessions.Count);
        Assert.Single(res.DuplicateBackupIds);
        Assert.All(res.Sessions, s => Assert.True(s.IsDuplicateId));
    }

    [Fact]
    public void WindowsVolumeIdentityProvider_ReadsRealDriveGuidAndSerial()
    {
        var provider = new WindowsVolumeIdentityProvider();
        var identity = provider.GetVolumeIdentity(@"C:\");
        Assert.False(string.IsNullOrWhiteSpace(identity.VolumeGuidPath));
        Assert.False(string.IsNullOrWhiteSpace(identity.VolumeSerialNumber));
        Assert.Equal("NTFS", identity.FileSystemFormat);
    }

    private static async Task WriteMinimalValidManifestAsync(string backupDir, string backupId)
    {
        Directory.CreateDirectory(backupDir);
        var manifest = new BackupManifest
        {
            BackupId = backupId,
            CreatedUtc = DateTimeOffset.UtcNow,
            CompletedUtc = DateTimeOffset.UtcNow,
            Status = BackupJobStatus.CompletedVerified,
            SourceRoots = [new SourceRootEntry("src-0", "Docs", @"C:\Docs", "src-0_Docs")],
            Totals = new BackupTotals(1, 1, 1, 0, 0, 0, 10),
            Files =
            [
                new BackupFileEntry(
                    "src-0",
                    "hello.txt",
                    10,
                    DateTimeOffset.UtcNow,
                    "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                    FileEntryStatus.Verified)
            ],
            SkippedEntries = [],
            AppVersion = "1.0.0"
        };

        await new JsonBackupProgressStore().SaveProgressAsync(backupDir, manifest);
    }

    private sealed class FixedFormatStorageInspector(string format, long freeBytes) : IStorageInspector
    {
        public bool IsDestinationAvailable(string destinationPath) => true;
        public DestinationHealth InspectDestination(string destinationPath) =>
            new(true, true, freeBytes, freeBytes * 2, format, null);
    }

    private sealed class FileSizeOverrideFileSystem(IFileSystem inner, string targetFile, long fakeSizeBytes) : IFileSystem
    {
        public FileSnapshot GetFileSnapshot(string path)
        {
            var snap = inner.GetFileSnapshot(path);
            return string.Equals(Path.GetFullPath(path), Path.GetFullPath(targetFile), StringComparison.OrdinalIgnoreCase)
                ? snap with { SizeBytes = fakeSizeBytes }
                : snap;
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

    private sealed class MapVolumeProvider(Dictionary<string, VolumeIdentity> map) : IVolumeIdentityProvider
    {
        public VolumeIdentity GetVolumeIdentity(string path) =>
            map.TryGetValue(path, out var id) ? id : new VolumeIdentity(null, null, null);
    }

    private sealed class EmptyRemovableDrives : IRemovableDriveProvider
    {
        public IReadOnlyList<string> GetReadyRemovableDriveRoots() => [];
    }
}
