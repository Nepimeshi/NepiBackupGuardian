using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;
using Xunit;

namespace NepiBackupGuardian.Core.Tests;

public sealed class SafetyGuardsTests
{
    [Theory]
    [InlineData(@"Documents\report.pdf")]
    [InlineData(@"Photos/2026/vacation.jpg")]
    public void ValidateRestorePath_AcceptsValidRelativePaths(string relativePath)
    {
        var result = PathGuard.ValidateRestorePath(@"C:\RestoreTarget", relativePath);
        Assert.True(result.IsValid);
        Assert.NotNull(result.ResolvedPath);
        Assert.StartsWith(@"C:\RestoreTarget\", result.ResolvedPath, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"..\secret.txt")]
    [InlineData(@"a\..\..\secret.txt")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData(@"file.txt:hiddenstream")]
    [InlineData(@"CON")]
    [InlineData(@"sub\nul.txt")]
    [InlineData(@"sub\trailingdot.")]
    [InlineData(@"sub\trailingspace ")]
    public void ValidateRestorePath_RejectsMaliciousOrInvalidPaths(string relativePath)
    {
        var result = PathGuard.ValidateRestorePath(@"C:\RestoreTarget", relativePath);
        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void RecursionGuard_DetectsDestinationInsideSource()
    {
        var isRecursive = RecursionGuard.IsDestinationInsideAnySource(
            @"C:\Users\Example\Documents\Backup",
            [@"C:\Users\Example\Documents"],
            out var conflicting);

        Assert.True(isRecursive);
        Assert.Equal(@"C:\Users\Example\Documents", conflicting);
    }

    [Fact]
    public void RecursionGuard_AllowsSiblingPrefix()
    {
        var isRecursive = RecursionGuard.IsDestinationInsideAnySource(
            @"C:\Users\Example\DocumentsBackup",
            [@"C:\Users\Example\Documents"],
            out _);

        Assert.False(isRecursive);
    }

    [Fact]
    public void SourceOverlapGuard_DetectsNestedAndDuplicateSources()
    {
        var overlaps = SourceOverlapGuard.FindOverlaps([
            @"C:\Users\Example\Documents",
            @"C:\Users\Example\Documents\Work",
            @"c:\users\example\documents"
        ]);

        Assert.Equal(3, overlaps.Count);
        Assert.Contains(overlaps, o => o.IsExactDuplicate);
        Assert.Contains(overlaps, o => !o.IsExactDuplicate);
    }

    [Fact]
    public void SourceModificationGuard_DetectsChangedSizeOrTimestamp()
    {
        var t0 = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);
        var before = new FileSnapshot(100, t0);
        var afterSame = new FileSnapshot(100, t0);
        var afterSize = new FileSnapshot(101, t0);
        var afterTime = new FileSnapshot(100, t0.AddSeconds(1));

        Assert.False(SourceModificationGuard.HasChanged(before, afterSame));
        Assert.True(SourceModificationGuard.HasChanged(before, afterSize));
        Assert.True(SourceModificationGuard.HasChanged(before, afterTime));
    }

    [Fact]
    public void ManifestSerializer_RoundTripsWithOptionalMachineMetadata()
    {
        var manifest = new BackupManifest
        {
            BackupId = "backup-001",
            CreatedUtc = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero),
            CompletedUtc = new DateTimeOffset(2026, 12, 19, 1, 5, 0, TimeSpan.Zero),
            Status = BackupJobStatus.CompletedVerified,
            Machine = null,
            SourceRoots = [new SourceRootEntry("src-0", "Documents", @"C:\Users\Example\Documents", "src-0_Documents")],
            Totals = new BackupTotals(1, 1, 1, 0, 0, 0, 123),
            Files = [new BackupFileEntry("src-0", "a.txt", 123, new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero), "abc", FileEntryStatus.Verified)],
            SkippedEntries = [],
            AppVersion = "0.1.0"
        };

        var json = BackupManifestSerializer.Serialize(manifest);
        Assert.DoesNotContain("\"machine\"", json);

        var loaded = BackupManifestSerializer.Deserialize(json);
        Assert.Equal(manifest.BackupId, loaded.BackupId);
        Assert.Null(loaded.Machine);
        Assert.Equal(BackupJobStatus.CompletedVerified, loaded.Status);
    }

    [Fact]
    public void DetermineFinalStatus_NeverReportsVerifiedWhenErrorsOrUnverifiedExist()
    {
        var t0 = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);

        var withChanged = new[] { new BackupFileEntry("s", "a", 1, t0, null, FileEntryStatus.SourceChangedDuringBackup) };
        Assert.Equal(BackupJobStatus.CompletedWithErrors, BackupManifestSerializer.DetermineFinalStatus(withChanged, false, false));

        var withCopiedOnly = new[] { new BackupFileEntry("s", "a", 1, t0, "h", FileEntryStatus.Copied) };
        Assert.Equal(BackupJobStatus.CompletedUnverified, BackupManifestSerializer.DetermineFinalStatus(withCopiedOnly, false, false));

        var allVerified = new[] { new BackupFileEntry("s", "a", 1, t0, "h", FileEntryStatus.Verified) };
        Assert.Equal(BackupJobStatus.DestinationDisconnected, BackupManifestSerializer.DetermineFinalStatus(allVerified, false, true));
        Assert.Equal(BackupJobStatus.Cancelled, BackupManifestSerializer.DetermineFinalStatus(allVerified, true, false));
        Assert.Equal(BackupJobStatus.CompletedVerified, BackupManifestSerializer.DetermineFinalStatus(allVerified, false, false));
    }
}
