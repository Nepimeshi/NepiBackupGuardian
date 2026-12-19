using System.Text.Json;
using System.Text.Json.Serialization;
using NepiBackupGuardian.Core.Models;

namespace NepiBackupGuardian.Core.Manifest;

public sealed record BackupManifest
{
    public const string CurrentSchemaVersion = "1.0";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required string BackupId { get; init; }
    public required DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }
    public BackupJobStatus Status { get; init; } = BackupJobStatus.InProgress;

    /// <summary>
    /// Optional identifying metadata. Null when the user opts out for privacy.
    /// </summary>
    public MachineMetadata? Machine { get; init; }

    public required IReadOnlyList<SourceRootEntry> SourceRoots { get; init; }
    public required BackupTotals Totals { get; init; }
    public required IReadOnlyList<BackupFileEntry> Files { get; init; }
    public required IReadOnlyList<SkippedEntry> SkippedEntries { get; init; }
    public required string AppVersion { get; init; }
}

public static class BackupManifestSerializer
{
    public static readonly JsonSerializerOptions DefaultOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Serialize(BackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest, DefaultOptions);
    }

    public static BackupManifest Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using (var doc = JsonDocument.Parse(json))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Manifest JSON root must be an object.");
            }

            if (doc.RootElement.TryGetProperty("schemaVersion", out var versionProp) ||
                doc.RootElement.TryGetProperty("SchemaVersion", out versionProp))
            {
                var version = versionProp.ValueKind == JsonValueKind.String ? versionProp.GetString() : null;
                if (!string.Equals(version, BackupManifest.CurrentSchemaVersion, StringComparison.Ordinal))
                {
                    throw new NotSupportedException(
                        $"Unsupported manifest schema version '{version}'. Expected '{BackupManifest.CurrentSchemaVersion}'.");
                }
            }
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(json, DefaultOptions)
            ?? throw new InvalidDataException("Manifest JSON deserialized to null.");

        if (!string.Equals(manifest.SchemaVersion, BackupManifest.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            throw new NotSupportedException(
                $"Unsupported manifest schema version '{manifest.SchemaVersion}'. Expected '{BackupManifest.CurrentSchemaVersion}'.");
        }

        return manifest;
    }

    /// <summary>
    /// Never reports CompletedVerified if any file failed, changed during backup, or was not verified.
    /// </summary>
    public static BackupJobStatus DetermineFinalStatus(
        IReadOnlyCollection<BackupFileEntry> files,
        bool wasCancelled,
        bool destinationDisconnected)
    {
        if (destinationDisconnected)
        {
            return BackupJobStatus.DestinationDisconnected;
        }

        if (wasCancelled)
        {
            return BackupJobStatus.Cancelled;
        }

        if (files.Any(f => f.Status is FileEntryStatus.Failed
            or FileEntryStatus.HashMismatch
            or FileEntryStatus.SourceChangedDuringBackup))
        {
            return BackupJobStatus.CompletedWithErrors;
        }

        if (files.Any(f => f.Status is FileEntryStatus.Copied or FileEntryStatus.Pending))
        {
            return BackupJobStatus.CompletedUnverified;
        }

        return BackupJobStatus.CompletedVerified;
    }
}
