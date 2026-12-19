using System.Text.Json;
using NepiBackupGuardian.Core.Abstractions;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;

namespace NepiBackupGuardian.Core.Engine;

public enum DiscoveredBackupState
{
    ValidCompleted,
    ValidCompletedWithErrors,
    ValidIncomplete,
    ValidCancelled,
    ValidDisconnected,
    CorruptedManifest,
    UnsupportedSchema,
    Unavailable
}

public sealed record DiscoveredBackupSession(
    string? BackupId,
    string BackupRootPath,
    string ManifestPath,
    DateTimeOffset? CreatedUtc,
    DateTimeOffset? CompletedUtc,
    long TotalBytes,
    long TotalFiles,
    BackupJobStatus? RecordedStatus,
    DiscoveredBackupState State,
    bool IsAvailable,
    bool IsDuplicateId,
    string? Error,
    IReadOnlyList<ManifestValidationIssue> ValidationIssues,
    string? MachineName = null,
    IReadOnlyList<string>? SourceDisplayNames = null,
    string? VolumeGuidPath = null,
    string? VolumeSerialNumber = null);

public sealed record BackupHistoryQuery(
    string? SearchText = null,
    DiscoveredBackupState? StateFilter = null,
    bool? OnlyAvailable = null,
    DateTimeOffset? CreatedAfterUtc = null,
    DateTimeOffset? CreatedBeforeUtc = null);

public sealed record BackupDiscoveryResult(
    IReadOnlyList<DiscoveredBackupSession> Sessions,
    IReadOnlyList<string> DuplicateBackupIds,
    IReadOnlyList<string> UnreachableRoots);

public interface IRemovableDriveProvider
{
    IReadOnlyList<string> GetReadyRemovableDriveRoots();
}

public interface IBackupCatalogStore
{
    Task SaveCatalogAsync(IReadOnlyList<DiscoveredBackupSession> sessions, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DiscoveredBackupSession>> LoadCatalogAsync(CancellationToken cancellationToken = default);
}

public sealed class BackupSessionDiscoveryService
{
    private readonly IFileSystem _fileSystem;
    private readonly IStorageInspector _storageInspector;
    private readonly IRemovableDriveProvider _removableDrives;
    private readonly IBackupCatalogStore _catalogStore;
    private readonly IVolumeIdentityProvider? _volumeIdentityProvider;

    public BackupSessionDiscoveryService(
        IFileSystem fileSystem,
        IStorageInspector storageInspector,
        IRemovableDriveProvider removableDrives,
        IBackupCatalogStore catalogStore,
        IVolumeIdentityProvider? volumeIdentityProvider = null)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _storageInspector = storageInspector ?? throw new ArgumentNullException(nameof(storageInspector));
        _removableDrives = removableDrives ?? throw new ArgumentNullException(nameof(removableDrives));
        _catalogStore = catalogStore ?? throw new ArgumentNullException(nameof(catalogStore));
        _volumeIdentityProvider = volumeIdentityProvider;
    }

    public async Task<BackupDiscoveryResult> DiscoverAsync(
        IEnumerable<string> searchRoots,
        bool includeRemovableDrives = true,
        int maxDepth = 2,
        CancellationToken cancellationToken = default)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in searchRoots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            roots.Add(PathGuard.NormalizeDirectoryPath(root));
        }

        if (includeRemovableDrives)
        {
            foreach (var driveRoot in _removableDrives.GetReadyRemovableDriveRoots())
            {
                roots.Add(PathGuard.NormalizeDirectoryPath(driveRoot));
            }
        }

        var discovered = new List<DiscoveredBackupSession>();
        var unreachableRoots = new List<string>();
        var seenBackupDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_storageInspector.IsDestinationAvailable(root) || !_fileSystem.DirectoryExists(root))
            {
                unreachableRoots.Add(root);
                continue;
            }

            var candidateDirs = EnumerateCandidateDirectories(root, Math.Clamp(maxDepth, 0, 5), cancellationToken);
            foreach (var dir in candidateDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seenBackupDirs.Add(dir))
                {
                    continue;
                }

                var manifestPath = Path.Combine(dir, "manifest.json");
                if (!_fileSystem.FileExists(manifestPath))
                {
                    continue;
                }

                var session = await InspectManifestAsync(dir, manifestPath, cancellationToken).ConfigureAwait(false);
                discovered.Add(session);
            }
        }

        var flagged = MarkDuplicateIds(discovered, out var duplicateIds);
        return new BackupDiscoveryResult(flagged, duplicateIds, unreachableRoots);
    }

    public async Task<BackupDiscoveryResult> RescanAndMergeHistoryAsync(
        IEnumerable<string> searchRoots,
        bool includeRemovableDrives = true,
        int maxDepth = 2,
        CancellationToken cancellationToken = default)
    {
        var existing = await _catalogStore.LoadCatalogAsync(cancellationToken).ConfigureAwait(false);
        var fresh = await DiscoverAsync(searchRoots, includeRemovableDrives, maxDepth, cancellationToken).ConfigureAwait(false);

        var merged = new Dictionary<string, DiscoveredBackupSession>(StringComparer.OrdinalIgnoreCase);

        foreach (var old in existing)
        {
            var available = _storageInspector.IsDestinationAvailable(old.BackupRootPath) &&
                            _fileSystem.DirectoryExists(old.BackupRootPath) &&
                            _fileSystem.FileExists(old.ManifestPath);

            merged[old.BackupRootPath] = available
                ? old with { IsAvailable = true }
                : old with { IsAvailable = false, State = DiscoveredBackupState.Unavailable };
        }

        foreach (var session in fresh.Sessions)
        {
            // Check whether this newly discovered path reliably represents a previously known
            // UNAVAILABLE backup whose removable drive received a different drive letter.
            if (!merged.ContainsKey(session.BackupRootPath) && !string.IsNullOrWhiteSpace(session.BackupId))
            {
                var sameIdAll = merged.Values
                    .Where(e => string.Equals(e.BackupId, session.BackupId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var unavailableSameId = sameIdAll.Where(e => !e.IsAvailable).ToList();
                var freshSameId = fresh.Sessions
                    .Where(f => string.Equals(f.BackupId, session.BackupId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Re-link ONLY when unambiguous: exactly 1 unavailable prior entry, NO currently available prior entry,
                // exactly 1 fresh entry for this BackupId, AND reliable volume identity match.
                if (sameIdAll.Count == 1 && unavailableSameId.Count == 1 && freshSameId.Count == 1)
                {
                    var oldEntry = unavailableSameId[0];
                    var oldVol = new VolumeIdentity(oldEntry.VolumeGuidPath, oldEntry.VolumeSerialNumber, null);
                    var newVol = new VolumeIdentity(session.VolumeGuidPath, session.VolumeSerialNumber, null);

                    if (VolumeIdentityMatcher.Compare(oldVol, newVol) == VolumeMatchResult.ReliableMatch)
                    {
                        merged.Remove(oldEntry.BackupRootPath);
                    }
                }
            }

            merged[session.BackupRootPath] = session;
        }

        var flagged = MarkDuplicateIds(merged.Values.OrderByDescending(s => s.CreatedUtc ?? DateTimeOffset.MinValue).ToList(), out var duplicateIds);
        await _catalogStore.SaveCatalogAsync(flagged, cancellationToken).ConfigureAwait(false);

        return new BackupDiscoveryResult(flagged, duplicateIds, fresh.UnreachableRoots);
    }

    public async Task<IReadOnlyList<DiscoveredBackupSession>> SearchHistoryAsync(
        BackupHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var all = await _catalogStore.LoadCatalogAsync(cancellationToken).ConfigureAwait(false);

        return all.Where(s =>
        {
            if (query.OnlyAvailable.HasValue && s.IsAvailable != query.OnlyAvailable.Value)
            {
                return false;
            }

            if (query.StateFilter.HasValue && s.State != query.StateFilter.Value)
            {
                return false;
            }

            if (query.CreatedAfterUtc.HasValue && (s.CreatedUtc is null || s.CreatedUtc < query.CreatedAfterUtc.Value))
            {
                return false;
            }

            if (query.CreatedBeforeUtc.HasValue && (s.CreatedUtc is null || s.CreatedUtc > query.CreatedBeforeUtc.Value))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(query.SearchText))
            {
                var q = query.SearchText.Trim();
                var matches =
                    Contains(s.BackupId, q) ||
                    Contains(s.BackupRootPath, q) ||
                    Contains(s.MachineName, q) ||
                    Contains(s.State.ToString(), q) ||
                    (s.RecordedStatus.HasValue && Contains(s.RecordedStatus.Value.ToString(), q)) ||
                    (s.SourceDisplayNames is not null && s.SourceDisplayNames.Any(n => Contains(n, q)));

                if (!matches)
                {
                    return false;
                }
            }

            return true;
        })
        .OrderByDescending(s => s.CreatedUtc ?? DateTimeOffset.MinValue)
        .ToList();
    }

    private async Task<DiscoveredBackupSession> InspectManifestAsync(
        string backupDir,
        string manifestPath,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_fileSystem.IsReparsePoint(backupDir) || _fileSystem.IsReparsePoint(manifestPath))
            {
                return new DiscoveredBackupSession(
                    BackupId: null,
                    BackupRootPath: backupDir,
                    ManifestPath: manifestPath,
                    CreatedUtc: null,
                    CompletedUtc: null,
                    TotalBytes: 0,
                    TotalFiles: 0,
                    RecordedStatus: null,
                    State: DiscoveredBackupState.CorruptedManifest,
                    IsAvailable: true,
                    IsDuplicateId: false,
                    Error: "Backup folder or manifest.json is a reparse point and was rejected.",
                    ValidationIssues: [new ManifestValidationIssue("path", "Reparse point rejected.")]);
            }

            await using var stream = _fileSystem.OpenRead(manifestPath);
            using var reader = new StreamReader(stream);
            var json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

            var manifest = BackupManifestSerializer.Deserialize(json);
            var validation = ManifestValidator.ValidateForRestore(manifest);

            var state = validation.IsValid
                ? MapState(manifest.Status)
                : DiscoveredBackupState.CorruptedManifest;

            var vol = _volumeIdentityProvider?.GetVolumeIdentity(backupDir);

            return new DiscoveredBackupSession(
                BackupId: manifest.BackupId,
                BackupRootPath: backupDir,
                ManifestPath: manifestPath,
                CreatedUtc: manifest.CreatedUtc,
                CompletedUtc: manifest.CompletedUtc,
                TotalBytes: manifest.Totals?.TotalBytes ?? 0,
                TotalFiles: manifest.Totals?.DiscoveredFiles ?? manifest.Files?.Count ?? 0,
                RecordedStatus: manifest.Status,
                State: state,
                IsAvailable: true,
                IsDuplicateId: false,
                Error: validation.IsValid ? null : $"Manifest validation failed with {validation.Issues.Count} issue(s).",
                ValidationIssues: validation.Issues,
                MachineName: manifest.Machine?.MachineName,
                SourceDisplayNames: manifest.SourceRoots?.Select(r => r.DisplayName).ToList(),
                VolumeGuidPath: vol?.VolumeGuidPath,
                VolumeSerialNumber: vol?.VolumeSerialNumber);
        }
        catch (NotSupportedException ex)
        {
            return new DiscoveredBackupSession(
                null, backupDir, manifestPath, null, null, 0, 0, null,
                DiscoveredBackupState.UnsupportedSchema, true, false, ex.Message, []);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new DiscoveredBackupSession(
                null, backupDir, manifestPath, null, null, 0, 0, null,
                DiscoveredBackupState.CorruptedManifest, true, false, ex.Message, []);
        }
    }

    private IEnumerable<string> EnumerateCandidateDirectories(
        string root,
        int maxDepth,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();

            bool isReparse;
            try
            {
                isReparse = _fileSystem.IsReparsePoint(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (isReparse)
            {
                continue;
            }

            yield return dir;

            if (depth >= maxDepth)
            {
                continue;
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = _fileSystem.EnumerateDirectories(dir).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                stack.Push((sub, depth + 1));
            }
        }
    }

    private static DiscoveredBackupState MapState(BackupJobStatus status) => status switch
    {
        BackupJobStatus.CompletedVerified => DiscoveredBackupState.ValidCompleted,
        BackupJobStatus.CompletedWithErrors or BackupJobStatus.CompletedUnverified => DiscoveredBackupState.ValidCompletedWithErrors,
        BackupJobStatus.Cancelled => DiscoveredBackupState.ValidCancelled,
        BackupJobStatus.DestinationDisconnected => DiscoveredBackupState.ValidDisconnected,
        BackupJobStatus.Pending or BackupJobStatus.InProgress => DiscoveredBackupState.ValidIncomplete,
        BackupJobStatus.Failed => DiscoveredBackupState.ValidCompletedWithErrors,
        _ => DiscoveredBackupState.ValidIncomplete
    };

    private static IReadOnlyList<DiscoveredBackupSession> MarkDuplicateIds(
        IReadOnlyList<DiscoveredBackupSession> sessions,
        out IReadOnlyList<string> duplicateIds)
    {
        var counts = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.BackupId))
            .GroupBy(s => s.BackupId!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        duplicateIds = counts.ToList();
        return sessions
            .Select(s => s.BackupId is not null && counts.Contains(s.BackupId)
                ? s with { IsDuplicateId = true }
                : s with { IsDuplicateId = false })
            .ToList();
    }

    private static bool Contains(string? source, string value) =>
        source is not null && source.Contains(value, StringComparison.OrdinalIgnoreCase);
}
