using System.Security.Cryptography;
using System.Text;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Infrastructure;
using Xunit;

namespace NepiBackupGuardian.Integration.Tests;

public sealed class ReleaseReliabilityTests : IDisposable
{
    private readonly string _tempRoot;

    public ReleaseReliabilityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"NepiRelTests_{Guid.NewGuid():N}");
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

    private static BackupEngine CreateBackupEngine() =>
        new(new WindowsFileSystem(), new StreamingSha256Provider(), new WindowsStorageInspector(), new JsonBackupProgressStore());

    private static RestoreEngine CreateRestoreEngine() =>
        new(new WindowsFileSystem(), new StreamingSha256Provider(), new WindowsStorageInspector(), new JsonBackupProgressStore(), new JsonRestoreProgressStore());

    [Fact]
    public async Task LargeFile64MB_StreamsVerifiesAndRestoresIdentically()
    {
        var src = Path.Combine(_tempRoot, "src_64mb");
        var bkDest = Path.Combine(_tempRoot, "bk_64mb");
        var rstDest = Path.Combine(_tempRoot, "rst_64mb");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(bkDest);
        Directory.CreateDirectory(rstDest);

        var largePath = Path.Combine(src, "video_64mb.bin");
        var chunk = new byte[1024 * 1024]; // 1 MB deterministic chunk
        var rng = new Random(2026);
        await using (var fs = File.Create(largePath))
        {
            for (var i = 0; i < 64; i++)
            {
                rng.NextBytes(chunk);
                await fs.WriteAsync(chunk);
            }
        }

        var origHash = await new StreamingSha256Provider().ComputeFileSha256Async(largePath);

        var bk = await CreateBackupEngine().ExecuteBackupAsync(new BackupRequest([src], bkDest, SafetyMarginBytes: 0, BufferSizeBytes: 512 * 1024));
        Assert.Equal(BackupJobStatus.CompletedVerified, bk.Manifest.Status);
        Assert.Equal(64L * 1024 * 1024, bk.Manifest.Totals.TotalBytes);

        var rst = await CreateRestoreEngine().ExecuteRestoreAsync(new RestoreRequest(bk.BackupRootPath, rstDest, RestoreSelection.All(), SafetyMarginBytes: 0, BufferSizeBytes: 512 * 1024));
        Assert.Equal(RestoreSessionStatus.CompletedVerified, rst.Report.Status);

        var restoredPath = Path.Combine(rstDest, bk.Manifest.SourceRoots[0].RelativeRoot, "video_64mb.bin");
        var restoredHash = await new StreamingSha256Provider().ComputeFileSha256Async(restoredPath);
        Assert.Equal(origHash, restoredHash);
    }

    [Fact]
    public async Task LargeDirectoryTree500Files_BacksUpAndRestoresCompletely()
    {
        var src = Path.Combine(_tempRoot, "src_500");
        var bkDest = Path.Combine(_tempRoot, "bk_500");
        var rstDest = Path.Combine(_tempRoot, "rst_500");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(bkDest);
        Directory.CreateDirectory(rstDest);

        for (var d = 0; d < 25; d++)
        {
            var dir = Path.Combine(src, $"folder_{d:D2}");
            Directory.CreateDirectory(dir);
            for (var f = 0; f < 20; f++)
            {
                await File.WriteAllTextAsync(Path.Combine(dir, $"item_{f:D2}.txt"), $"dir={d},file={f}", Encoding.UTF8);
            }
        }

        var bk = await CreateBackupEngine().ExecuteBackupAsync(new BackupRequest([src], bkDest, SafetyMarginBytes: 0, ProgressPersistIntervalFiles: 50));
        Assert.Equal(BackupJobStatus.CompletedVerified, bk.Manifest.Status);
        Assert.Equal(500, bk.Manifest.Totals.VerifiedFiles);

        var rst = await CreateRestoreEngine().ExecuteRestoreAsync(new RestoreRequest(bk.BackupRootPath, rstDest, RestoreSelection.All(), SafetyMarginBytes: 0, ProgressPersistIntervalFiles: 50));
        Assert.Equal(RestoreSessionStatus.CompletedVerified, rst.Report.Status);
        Assert.Equal(500, rst.Report.Totals.RestoredVerifiedFiles);
    }

    [Fact]
    public async Task LongPathOver260Chars_BacksUpVerifiesAndRestores()
    {
        var src = Path.Combine(_tempRoot, "src_long");
        var bkDest = Path.Combine(_tempRoot, "bk_long");
        var rstDest = Path.Combine(_tempRoot, "rst_long");
        Directory.CreateDirectory(bkDest);
        Directory.CreateDirectory(rstDest);

        // Build > 270 char nested path using extended-length prefix for test creation
        var nested = src;
        for (var i = 0; i < 6; i++)
        {
            nested = Path.Combine(nested, $"segment_{i}_abcdefghijklmnopqrstuvwxyz");
        }

        Directory.CreateDirectory(nested);
        var longFile = Path.Combine(nested, "deeply_nested_verification_document.txt");
        Assert.True(longFile.Length > 260, $"Expected > 260 chars, got {longFile.Length}");
        await File.WriteAllTextAsync(longFile, "long path content verified");

        var bk = await CreateBackupEngine().ExecuteBackupAsync(new BackupRequest([src], bkDest, SafetyMarginBytes: 0));
        Assert.Equal(BackupJobStatus.CompletedVerified, bk.Manifest.Status);
        Assert.Equal(1, bk.Manifest.Totals.VerifiedFiles);

        var rst = await CreateRestoreEngine().ExecuteRestoreAsync(new RestoreRequest(bk.BackupRootPath, rstDest, RestoreSelection.All(), SafetyMarginBytes: 0));
        Assert.Equal(RestoreSessionStatus.CompletedVerified, rst.Report.Status);
        Assert.Equal(1, rst.Report.Totals.RestoredVerifiedFiles);
    }
}
