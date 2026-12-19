using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Security;

public sealed record ManifestValidationIssue(string Field, string Message);

public sealed record ManifestValidationResult(
    bool IsValid,
    IReadOnlyList<ManifestValidationIssue> Issues);

public static class ManifestValidator
{
    public static ManifestValidationResult ValidateForRestore(BackupManifest? manifest)
    {
        var issues = new List<ManifestValidationIssue>();
        if (manifest is null)
        {
            issues.Add(new ManifestValidationIssue("manifest", "Manifest is null."));
            return new ManifestValidationResult(false, issues);
        }

        if (!string.Equals(manifest.SchemaVersion, BackupManifest.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            issues.Add(new ManifestValidationIssue("schemaVersion", $"Unsupported schema version '{manifest.SchemaVersion}'."));
        }

        if (string.IsNullOrWhiteSpace(manifest.BackupId))
        {
            issues.Add(new ManifestValidationIssue("backupId", "BackupId is empty."));
        }

        if (manifest.SourceRoots is null)
        {
            issues.Add(new ManifestValidationIssue("sourceRoots", "SourceRoots is null."));
        }

        if (manifest.Files is null)
        {
            issues.Add(new ManifestValidationIssue("files", "Files collection is null."));
        }

        if (issues.Count > 0)
        {
            return new ManifestValidationResult(false, issues);
        }

        var rootIds = new HashSet<string>(StringComparer.Ordinal);
        var rootRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in manifest.SourceRoots!)
        {
            if (string.IsNullOrWhiteSpace(root.Id))
            {
                issues.Add(new ManifestValidationIssue("sourceRoots.id", "Source root Id is empty."));
                continue;
            }

            if (!rootIds.Add(root.Id))
            {
                issues.Add(new ManifestValidationIssue("sourceRoots.id", $"Duplicate source root Id '{root.Id}'."));
            }

            var relRootError = PathGuard.ValidateSegment(root.RelativeRoot);
            if (relRootError is not null)
            {
                issues.Add(new ManifestValidationIssue($"sourceRoots[{root.Id}].relativeRoot", relRootError));
            }
            else if (!rootRelativePaths.Add(root.RelativeRoot))
            {
                issues.Add(new ManifestValidationIssue($"sourceRoots[{root.Id}].relativeRoot", $"Duplicate RelativeRoot '{root.RelativeRoot}'."));
            }
        }

        var seenFileKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifest.Files!.Count; i++)
        {
            var entry = manifest.Files[i];
            if (entry is null)
            {
                issues.Add(new ManifestValidationIssue($"files[{i}]", "File entry is null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.SourceRootId) || !rootIds.Contains(entry.SourceRootId))
            {
                issues.Add(new ManifestValidationIssue($"files[{i}].sourceRootId", $"Unknown source root Id '{entry.SourceRootId}'."));
            }

            if (entry.SizeBytes < 0)
            {
                issues.Add(new ManifestValidationIssue($"files[{i}].sizeBytes", $"Negative file size '{entry.SizeBytes}'."));
            }

            var pathCheck = PathGuard.ValidateRestorePath(@"C:\__nepi_virtual_root__", entry.RelativePath);
            if (!pathCheck.IsValid)
            {
                issues.Add(new ManifestValidationIssue($"files[{i}].relativePath", pathCheck.Error ?? "Invalid relative path."));
            }
            else
            {
                var key = $"{entry.SourceRootId}|{entry.RelativePath.Replace('/', '\\')}";
                if (!seenFileKeys.Add(key))
                {
                    issues.Add(new ManifestValidationIssue($"files[{i}].relativePath", $"Duplicate manifest file entry '{entry.RelativePath}' under root '{entry.SourceRootId}'."));
                }
            }

            if (entry.Status is FileEntryStatus.Verified or FileEntryStatus.Copied)
            {
                if (!IsValidSha256Hex(entry.Sha256))
                {
                    issues.Add(new ManifestValidationIssue($"files[{i}].sha256", $"Invalid or missing SHA-256 hash for '{entry.RelativePath}'."));
                }
            }
        }

        return new ManifestValidationResult(issues.Count == 0, issues);
    }

    public static bool IsValidSha256Hex(string? hash)
    {
        if (string.IsNullOrEmpty(hash) || hash.Length != 64)
        {
            return false;
        }

        foreach (var c in hash)
        {
            var isHex = (c >= '0' && c <= '9') ||
                        (c >= 'a' && c <= 'f') ||
                        (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}
