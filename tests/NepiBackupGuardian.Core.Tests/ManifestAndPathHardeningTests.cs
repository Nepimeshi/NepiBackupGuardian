using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;
using Xunit;

namespace NepiBackupGuardian.Core.Tests;

public sealed class ManifestAndPathHardeningTests
{
    private const string ValidHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Theory]
    [InlineData(@"CON.tar.gz")]
    [InlineData(@"sub\NUL.foo.bar")]
    [InlineData(@"COM1.txt")]
    [InlineData(@"LPT9.log")]
    [InlineData(@"CLOCK$")]
    [InlineData(@"CONIN$")]
    [InlineData(@"CONOUT$")]
    [InlineData("sub\\file\u202Etxt.exe")]
    [InlineData(@"C:relative.txt")]
    [InlineData(@"folder\file.txt:zone.identifier")]
    [InlineData(@"folder\\double.txt")]
    [InlineData(@"folder/./same.txt")]
    [InlineData(@"folder/../escape.txt")]
    [InlineData(@"\\evil\share\a.txt")]
    [InlineData(@"/etc/passwd")]
    public void PathGuard_RejectsHardenedWindowsEdgeCases(string maliciousPath)
    {
        var result = PathGuard.ValidateRestorePath(@"C:\SafeRestore", maliciousPath);
        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void ManifestValidator_AcceptsValidManifest()
    {
        var manifest = CreateValidManifest("Documents\\notes.txt", ValidHash);
        var result = ManifestValidator.ValidateForRestore(manifest);
        Assert.True(result.IsValid);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void ManifestValidator_RejectsMaliciousRelativeRootAndTraversalFile()
    {
        var manifest = new BackupManifest
        {
            BackupId = "b1",
            CreatedUtc = DateTimeOffset.UtcNow,
            Status = BackupJobStatus.CompletedVerified,
            SourceRoots = [new SourceRootEntry("src-0", "Docs", @"C:\Docs", @"..\escape")],
            Totals = new BackupTotals(1, 1, 1, 0, 0, 0, 10),
            Files = [new BackupFileEntry("src-0", @"..\..\evil.txt", 10, DateTimeOffset.UtcNow, ValidHash, FileEntryStatus.Verified)],
            SkippedEntries = [],
            AppVersion = "0.3.0"
        };

        var result = ManifestValidator.ValidateForRestore(manifest);
        Assert.False(result.IsValid);
        Assert.True(result.Issues.Count >= 2);
    }

    [Fact]
    public void ManifestValidator_RejectsInvalidHashNegativeSizeAndDuplicates()
    {
        var now = DateTimeOffset.UtcNow;
        var manifest = new BackupManifest
        {
            BackupId = "b2",
            CreatedUtc = now,
            Status = BackupJobStatus.CompletedVerified,
            SourceRoots = [new SourceRootEntry("src-0", "Docs", @"C:\Docs", "src-0_Docs")],
            Totals = new BackupTotals(2, 2, 2, 0, 0, 0, 10),
            Files =
            [
                new BackupFileEntry("src-0", "a.txt", -5, now, "not-a-hash", FileEntryStatus.Verified),
                new BackupFileEntry("src-0", "a.txt", 5, now, ValidHash, FileEntryStatus.Verified)
            ],
            SkippedEntries = [],
            AppVersion = "0.3.0"
        };

        var result = ManifestValidator.ValidateForRestore(manifest);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Field.Contains("sizeBytes"));
        Assert.Contains(result.Issues, i => i.Field.Contains("sha256"));
        Assert.Contains(result.Issues, i => i.Message.Contains("Duplicate"));
    }

    [Fact]
    public void RestoreDetermineFinalStatus_DistinguishesAllOutcomesAccurately()
    {
        var ok = new RestoreFileResult("s", "a", "t", 1, ValidHash, ValidHash, RestoreFileOutcome.RestoredVerified);
        var bad = new RestoreFileResult("s", "b", "t", 1, ValidHash, null, RestoreFileOutcome.SourceHashMismatch);
        var pending = new RestoreFileResult("s", "c", "t", 1, ValidHash, null, RestoreFileOutcome.Pending);

        Assert.Equal(RestoreSessionStatus.CompletedVerified, RestoreEngine.DetermineFinalStatus([ok], false, false, false));
        Assert.Equal(RestoreSessionStatus.Partial, RestoreEngine.DetermineFinalStatus([ok, bad], false, false, false));
        Assert.Equal(RestoreSessionStatus.Failed, RestoreEngine.DetermineFinalStatus([bad], false, false, false));
        Assert.Equal(RestoreSessionStatus.Partial, RestoreEngine.DetermineFinalStatus([ok, pending], false, false, false));
        Assert.Equal(RestoreSessionStatus.Cancelled, RestoreEngine.DetermineFinalStatus([ok], true, false, false));
        Assert.Equal(RestoreSessionStatus.SourceDisconnected, RestoreEngine.DetermineFinalStatus([ok], false, true, false));
        Assert.Equal(RestoreSessionStatus.DestinationDisconnected, RestoreEngine.DetermineFinalStatus([ok], false, false, true));
    }

    private static BackupManifest CreateValidManifest(string relativePath, string hash) => new()
    {
        BackupId = "backup-valid",
        CreatedUtc = DateTimeOffset.UtcNow,
        CompletedUtc = DateTimeOffset.UtcNow,
        Status = BackupJobStatus.CompletedVerified,
        SourceRoots = [new SourceRootEntry("src-0", "Documents", @"C:\Users\Example\Documents", "src-0_Documents")],
        Totals = new BackupTotals(1, 1, 1, 0, 0, 0, 0),
        Files = [new BackupFileEntry("src-0", relativePath, 0, DateTimeOffset.UtcNow, hash, FileEntryStatus.Verified)],
        SkippedEntries = [],
        AppVersion = "0.3.0"
    };
}
