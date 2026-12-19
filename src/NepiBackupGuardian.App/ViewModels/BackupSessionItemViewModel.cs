using NepiBackupGuardian.App.Services;
using NepiBackupGuardian.Core.Engine;

namespace NepiBackupGuardian.App.ViewModels;

public sealed class BackupSessionItemViewModel
{
    public DiscoveredBackupSession Session { get; }

    public BackupSessionItemViewModel(DiscoveredBackupSession session)
    {
        Session = session;
    }

    public string BackupId => string.IsNullOrWhiteSpace(Session.BackupId) ? "(unreadable ID)" : Session.BackupId!;
    public string BackupRootPath => Session.BackupRootPath;
    public string CreatedText => Session.CreatedUtc?.ToLocalTime().ToString("MMM d, yyyy 'at' h:mm tt") ?? "Unknown date";
    public string SizeText => AppServices.FormatBytes(Session.TotalBytes);
    public string FileCountText => $"{Session.TotalFiles:N0} files";
    public string SourcesSummary => Session.SourceDisplayNames is { Count: > 0 }
        ? string.Join(", ", Session.SourceDisplayNames)
        : "No source summary";
    public string StateLabel => AppServices.FriendlyStateLabel(Session.State);
    public bool IsDuplicateId => Session.IsDuplicateId;
    public bool IsAvailable => Session.IsAvailable;
    public bool CanRestore => Session.IsAvailable && Session.State is
        DiscoveredBackupState.ValidCompleted or
        DiscoveredBackupState.ValidCompletedWithErrors or
        DiscoveredBackupState.ValidCancelled or
        DiscoveredBackupState.ValidIncomplete or
        DiscoveredBackupState.ValidDisconnected;

    public string BadgeKind => Session.State switch
    {
        DiscoveredBackupState.ValidCompleted => "Success",
        DiscoveredBackupState.ValidCompletedWithErrors or DiscoveredBackupState.ValidIncomplete or DiscoveredBackupState.ValidDisconnected => "Warning",
        DiscoveredBackupState.CorruptedManifest or DiscoveredBackupState.UnsupportedSchema => "Danger",
        _ => "Neutral"
    };

    public string? ErrorText => Session.Error;
    public string? MachineName => Session.MachineName;
    public int ValidationIssueCount => Session.ValidationIssues.Count;
    public string ValidationDetails => Session.ValidationIssues.Count == 0
        ? "No manifest validation issues."
        : string.Join(Environment.NewLine, Session.ValidationIssues.Select(i => $"• {i.Field}: {i.Message}"));
}
