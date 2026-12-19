using System.Collections.ObjectModel;
using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;

namespace NepiBackupGuardian.App.ViewModels;

public sealed class HomeViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private bool _isLoading;
    private int _totalBackups;
    private int _verifiedBackups;
    private string _lastBackupSummary = "No backups found yet";

    public HomeViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;

        StartBackupCommand = new RelayCommand(() => _main.NavigateTo(AppPage.Backup));
        StartRestoreCommand = new RelayCommand(() => _main.NavigateTo(AppPage.Restore));
        ViewHistoryCommand = new RelayCommand(() => _main.NavigateTo(AppPage.History));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        RestoreItemCommand = new RelayCommand<BackupSessionItemViewModel>(item =>
        {
            if (item is not null && item.CanRestore)
            {
                _main.OpenRestoreForBackup(item.BackupRootPath);
            }
        });
    }

    public ObservableCollection<BackupSessionItemViewModel> RecentBackups { get; } = [];

    public RelayCommand StartBackupCommand { get; }
    public RelayCommand StartRestoreCommand { get; }
    public RelayCommand ViewHistoryCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand<BackupSessionItemViewModel> RestoreItemCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public int TotalBackups
    {
        get => _totalBackups;
        private set => SetProperty(ref _totalBackups, value);
    }

    public int VerifiedBackups
    {
        get => _verifiedBackups;
        private set => SetProperty(ref _verifiedBackups, value);
    }

    public string LastBackupSummary
    {
        get => _lastBackupSummary;
        private set => SetProperty(ref _lastBackupSummary, value);
    }

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var cached = await _services.BackupCatalogStore.LoadCatalogAsync();
            var ordered = cached
                .OrderByDescending(s => s.CreatedUtc ?? DateTimeOffset.MinValue)
                .ToList();

            RecentBackups.Clear();
            foreach (var session in ordered.Take(5))
            {
                RecentBackups.Add(new BackupSessionItemViewModel(session));
            }

            TotalBackups = ordered.Count;
            VerifiedBackups = ordered.Count(s => s.State == Core.Engine.DiscoveredBackupState.ValidCompleted);

            var latest = ordered.FirstOrDefault();
            LastBackupSummary = latest is null
                ? "No backups found yet. Use New Backup or rescan in Backup History."
                : $"Last backup: {latest.CreatedUtc?.ToLocalTime().ToString("MMM d, yyyy h:mm tt") ?? "Unknown date"} • {AppServices.FriendlyStateLabel(latest.State)} • {AppServices.FormatBytes(latest.TotalBytes)}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
