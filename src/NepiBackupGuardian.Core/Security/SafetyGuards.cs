using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Security;

public sealed record PathValidationResult(bool IsValid, string? ResolvedPath, string? Error);

public static class PathGuard
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// Validates a manifest relative path against path traversal and Windows filesystem edge cases.
    /// </summary>
    public static PathValidationResult ValidateRestorePath(string targetRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            return new PathValidationResult(false, null, "Target root path is empty.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return new PathValidationResult(false, null, "Relative path is empty.");
        }

        if (relativePath.IndexOf('\0') >= 0 || relativePath.Any(c => char.IsControl(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
        {
            return new PathValidationResult(false, null, "Relative path contains control, format, or null characters.");
        }

        if (Path.IsPathRooted(relativePath) || relativePath.StartsWith('\\') || relativePath.StartsWith('/'))
        {
            return new PathValidationResult(false, null, "Relative path must not be absolute or rooted.");
        }

        // Reject drive prefixes (e.g. C:foo) and NTFS alternate data streams (e.g. file.txt:stream)
        if (relativePath.Contains(':'))
        {
            return new PathValidationResult(false, null, "Relative path must not contain ':' (drive letter or alternate data stream).");
        }

        var segments = relativePath.Split(['\\', '/'], StringSplitOptions.None);
        foreach (var segment in segments)
        {
            var segmentError = ValidateSegment(segment);
            if (segmentError is not null)
            {
                return new PathValidationResult(false, null, segmentError);
            }
        }

        var normalizedRoot = NormalizeDirectoryPath(targetRoot);
        var normalizedRelative = string.Join(Path.DirectorySeparatorChar, segments);
        var candidatePath = Path.GetFullPath(Path.Combine(normalizedRoot, normalizedRelative));

        var rootWithSeparator = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        if (!candidatePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return new PathValidationResult(false, null, "Resolved restore path escapes the target root directory.");
        }

        return new PathValidationResult(true, candidatePath, null);
    }

    /// <summary>
    /// Validates a single directory or file name segment (no separators, traversal, ADS, or Windows reserved names).
    /// </summary>
    public static string? ValidateSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return "Relative path contains an empty segment.";
        }

        if (segment.Contains('\\') || segment.Contains('/'))
        {
            return $"Path segment '{segment}' must not contain path separators.";
        }

        if (segment.IndexOf('\0') >= 0 || segment.Any(c => char.IsControl(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
        {
            return $"Path segment '{segment}' contains control, format, or null characters.";
        }

        if (segment.Contains(':'))
        {
            return $"Path segment '{segment}' must not contain ':'.";
        }

        if (segment is "." or "..")
        {
            return $"Relative path contains forbidden traversal segment '{segment}'.";
        }

        if (segment.EndsWith('.') || segment.EndsWith(' '))
        {
            return $"Path segment '{segment}' ends with a trailing dot or space.";
        }

        if (segment.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            return $"Path segment '{segment}' contains invalid filename characters.";
        }

        // Windows checks reserved device names against the prefix before the FIRST dot, ignoring trailing spaces.
        var dotIndex = segment.IndexOf('.');
        var firstDotPrefix = (dotIndex >= 0 ? segment[..dotIndex] : segment).TrimEnd(' ');
        if (ReservedDeviceNames.Contains(segment) || ReservedDeviceNames.Contains(firstDotPrefix))
        {
            return $"Path segment '{segment}' uses a reserved Windows device name.";
        }

        return null;
    }

    /// <summary>
    /// Checks whether root or any existing intermediate directory/file up to candidatePath is a reparse point.
    /// </summary>
    public static bool HasReparsePointInChain(
        string rootDirectory,
        string candidatePath,
        Abstractions.IFileSystem fileSystem,
        out string? reparsePath)
    {
        var normalizedRoot = NormalizeDirectoryPath(rootDirectory);
        var normalizedCandidate = Path.GetFullPath(candidatePath);

        if (fileSystem.DirectoryExists(normalizedRoot) && fileSystem.IsReparsePoint(normalizedRoot))
        {
            reparsePath = normalizedRoot;
            return true;
        }

        var relative = Path.GetRelativePath(normalizedRoot, normalizedCandidate);
        if (relative is "." or "")
        {
            reparsePath = null;
            return false;
        }

        var current = normalizedRoot;
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if ((fileSystem.DirectoryExists(current) || fileSystem.FileExists(current)) &&
                fileSystem.IsReparsePoint(current))
            {
                reparsePath = current;
                return true;
            }
        }

        reparsePath = null;
        return false;
    }

    public static string NormalizeDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

public static class RecursionGuard
{
    public static bool IsDestinationInsideAnySource(
        string destinationPath,
        IEnumerable<string> sourcePaths,
        out string? conflictingSource)
    {
        var dest = PathGuard.NormalizeDirectoryPath(destinationPath);
        var destWithSep = dest + Path.DirectorySeparatorChar;

        foreach (var source in sourcePaths)
        {
            var src = PathGuard.NormalizeDirectoryPath(source);
            var srcWithSep = src + Path.DirectorySeparatorChar;

            if (string.Equals(dest, src, StringComparison.OrdinalIgnoreCase) ||
                destWithSep.StartsWith(srcWithSep, StringComparison.OrdinalIgnoreCase))
            {
                conflictingSource = source;
                return true;
            }
        }

        conflictingSource = null;
        return false;
    }
}

public static class SourceOverlapGuard
{
    public sealed record OverlapPair(string ParentPath, string ChildOrDuplicatePath, bool IsExactDuplicate);

    public static IReadOnlyList<OverlapPair> FindOverlaps(IEnumerable<string> sourcePaths)
    {
        var normalized = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => (Original: p, Normalized: PathGuard.NormalizeDirectoryPath(p)))
            .ToList();

        var overlaps = new List<OverlapPair>();
        for (var i = 0; i < normalized.Count; i++)
        {
            for (var j = i + 1; j < normalized.Count; j++)
            {
                var a = normalized[i];
                var b = normalized[j];

                if (string.Equals(a.Normalized, b.Normalized, StringComparison.OrdinalIgnoreCase))
                {
                    overlaps.Add(new OverlapPair(a.Original, b.Original, true));
                    continue;
                }

                var aPrefix = a.Normalized + Path.DirectorySeparatorChar;
                var bPrefix = b.Normalized + Path.DirectorySeparatorChar;

                if (bPrefix.StartsWith(aPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    overlaps.Add(new OverlapPair(a.Original, b.Original, false));
                }
                else if (aPrefix.StartsWith(bPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    overlaps.Add(new OverlapPair(b.Original, a.Original, false));
                }
            }
        }

        return overlaps;
    }
}

public static class SourceModificationGuard
{
    public static bool HasChanged(FileSnapshot beforeCopy, FileSnapshot afterCopy) =>
        !beforeCopy.Matches(afterCopy);
}

public sealed record OversizedFileInfo(string FullPath, string RelativePath, long SizeBytes);

public sealed class Fat32FileSizeLimitException : IOException
{
    public IReadOnlyList<OversizedFileInfo> OversizedFiles { get; }

    public Fat32FileSizeLimitException(IReadOnlyList<OversizedFileInfo> oversizedFiles, string message)
        : base(message)
    {
        OversizedFiles = oversizedFiles;
    }
}

public static class SpaceGuard
{
    public const long DefaultSafetyMarginBytes = 256L * 1024 * 1024; // 256 MB
    public const long Fat32MaxFileSizeBytes = uint.MaxValue; // 4,294,967,295 bytes

    public sealed record SpaceCheckResult(
        bool HasSufficientSpace,
        long RequiredBytes,
        long? AvailableBytes,
        string? Warning,
        bool HasFat32OversizedFile = false);

    public static bool IsFat32(string? fileSystemFormat) =>
        string.Equals(fileSystemFormat, "FAT32", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<OversizedFileInfo> FindOversizedFilesForFat32(
        IEnumerable<(string FullPath, string RelativePath, long SizeBytes)> files,
        string? fileSystemFormat)
    {
        if (!IsFat32(fileSystemFormat))
        {
            return [];
        }

        return files
            .Where(f => f.SizeBytes > Fat32MaxFileSizeBytes)
            .Select(f => new OversizedFileInfo(f.FullPath, f.RelativePath, f.SizeBytes))
            .ToList();
    }

    public static SpaceCheckResult Evaluate(
        DestinationHealth destination,
        long estimatedTotalBytes,
        long largestSingleFileBytes = 0,
        long safetyMarginBytes = DefaultSafetyMarginBytes)
    {
        var required = estimatedTotalBytes + Math.Max(0, safetyMarginBytes);

        if (!destination.IsAccessible || !destination.IsWritable || destination.FreeBytes is null)
        {
            return new SpaceCheckResult(
                false,
                required,
                destination.FreeBytes,
                destination.Error ?? "Destination is not accessible or writable.");
        }

        var fat32Oversized = IsFat32(destination.FileSystemFormat) &&
                             largestSingleFileBytes > Fat32MaxFileSizeBytes;

        if (fat32Oversized)
        {
            return new SpaceCheckResult(
                HasSufficientSpace: false,
                RequiredBytes: required,
                AvailableBytes: destination.FreeBytes.Value,
                Warning: $"FAT32 destination cannot store files larger than {Fat32MaxFileSizeBytes:N0} bytes (4 GiB - 1). Largest selected file: {largestSingleFileBytes:N0} bytes.",
                HasFat32OversizedFile: true);
        }

        var sufficient = destination.FreeBytes.Value >= required;
        string? warning = sufficient
            ? null
            : $"Insufficient space. Required: {required:N0} bytes, Available: {destination.FreeBytes.Value:N0} bytes.";

        return new SpaceCheckResult(sufficient, required, destination.FreeBytes.Value, warning);
    }
}
