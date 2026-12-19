using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;
using Xunit;

namespace NepiBackupGuardian.Core.Tests;

public sealed class Fat32AndVolumeIdentityTests
{
    [Fact]
    public void Fat32MaxFileSizeConstant_EqualsUInt32MaxValue()
    {
        Assert.Equal((long)uint.MaxValue, SpaceGuard.Fat32MaxFileSizeBytes);
        Assert.Equal(4_294_967_295L, SpaceGuard.Fat32MaxFileSizeBytes);
    }

    [Fact]
    public void SpaceGuard_AllowsExactFat32MaxFileSize()
    {
        var dest = new DestinationHealth(true, true, 10_000_000_000L, 20_000_000_000L, "FAT32", null);
        var result = SpaceGuard.Evaluate(dest, estimatedTotalBytes: uint.MaxValue, largestSingleFileBytes: uint.MaxValue, safetyMarginBytes: 0);

        Assert.True(result.HasSufficientSpace);
        Assert.False(result.HasFat32OversizedFile);
        Assert.Null(result.Warning);
    }

    [Fact]
    public void SpaceGuard_BlocksOneByteAboveFat32MaxFileSize()
    {
        var overByOne = (long)uint.MaxValue + 1L;
        var dest = new DestinationHealth(true, true, 10_000_000_000L, 20_000_000_000L, "FAT32", null);
        var result = SpaceGuard.Evaluate(dest, estimatedTotalBytes: overByOne, largestSingleFileBytes: overByOne, safetyMarginBytes: 0);

        Assert.False(result.HasSufficientSpace);
        Assert.True(result.HasFat32OversizedFile);
        Assert.Contains("FAT32", result.Warning);
        Assert.Contains("4,294,967,295", result.Warning);
    }

    [Theory]
    [InlineData("NTFS")]
    [InlineData("exFAT")]
    public void SpaceGuard_AllowsFileAbove4GiBOnNtfsAndExFat(string format)
    {
        var overByOne = (long)uint.MaxValue + 1L;
        var dest = new DestinationHealth(true, true, 10_000_000_000L, 20_000_000_000L, format, null);
        var result = SpaceGuard.Evaluate(dest, estimatedTotalBytes: overByOne, largestSingleFileBytes: overByOne, safetyMarginBytes: 0);

        Assert.True(result.HasSufficientSpace);
        Assert.False(result.HasFat32OversizedFile);
    }

    [Fact]
    public void VolumeIdentityMatcher_MatchesAndDistinguishesAccurately()
    {
        var guidA = @"\\?\Volume{11111111-1111-1111-1111-111111111111}\";
        var guidB = @"\\?\Volume{22222222-2222-2222-2222-222222222222}\";

        Assert.Equal(VolumeMatchResult.ReliableMatch,
            VolumeIdentityMatcher.Compare(new(guidA, "AAAA1111", "FAT32"), new(guidA.ToUpperInvariant().TrimEnd('\\'), "AAAA1111", "FAT32")));

        // Conflicting GUIDs always indicate different volumes, even if serial numbers collide
        Assert.Equal(VolumeMatchResult.DifferentVolume,
            VolumeIdentityMatcher.Compare(new(guidA, "SAME0001", "FAT32"), new(guidB, "SAME0001", "FAT32")));

        // Fallback to serial when GUID unavailable on one or both
        Assert.Equal(VolumeMatchResult.ReliableMatch,
            VolumeIdentityMatcher.Compare(new(null, "BEEF1234", "FAT32"), new(guidA, "beef1234", "FAT32")));

        Assert.Equal(VolumeMatchResult.DifferentVolume,
            VolumeIdentityMatcher.Compare(new(null, "11111111", "FAT32"), new(null, "22222222", "FAT32")));

        // Missing or non-overlapping identifiers are Ambiguous
        Assert.Equal(VolumeMatchResult.Ambiguous,
            VolumeIdentityMatcher.Compare(new(null, null, null), new(null, null, null)));

        Assert.Equal(VolumeMatchResult.Ambiguous,
            VolumeIdentityMatcher.Compare(new(guidA, null, null), new(null, "ABCD1234", null)));
    }
}
