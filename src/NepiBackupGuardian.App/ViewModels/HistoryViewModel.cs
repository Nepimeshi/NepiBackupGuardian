using System.Collections.ObjectModel;
using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;
using NepiBackupGuardian.Core.Engine;

namespace NepiBackupGuardian.App.ViewModels;

public sealed record HistoryStateFilterOption(string Label, DiscoveredBackupState? State);

public sealed class HistoryViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private string _searchText = string.Empty;
    private HistoryStateFilterOption _selectedStateFilter;
    private bool _onlyAvailable;
    private bool _isScanning;
    private BackupSessionItemViewModel? _selectedSession;
    private string? _bannerMessage;
    private bool _bannerIsError;
    private int _duplicateIdCount;

    public HistoryViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;

        StateFilters =
        [
            new("All statuses", null),
            new("Completed", DiscoveredBackupState.ValidCompleted),
            new("With errors", DiscoveredBackupState.ValidCompletedWithErrors),
            new("Incomplete", DiscoveredBackupState.ValidIncomplete),
            new("Cancelled", DiscoveredBackupState.ValidCancelled),
            new("Disconnected", DiscoveredBackupState.ValidDisconnected),
            new("Corrupted manifest", DiscoveredBackupState.CorruptedManifest),
            new("Unsupported schema", DiscoveredBackupState.UnsupportedSchema),
            new("Unavailable", DiscoveredBackupState.Unavailable)
        ];
        _selectedStateFilter = StateFilters[0];

        SearchCommand = new AsyncRelayCommand(ApplyFilterAsync);
        RescanCommand = new AsyncRelayCommand(RescanAsync);
        AddFolderAndScanCommand = new AsyncRelayCommand(AddFolderAndScanAsync);
        RestoreSelectedCommand = new RelayCommand(
            () =>
            {
                if (SelectedSession is { CanRestore: true })
                {
                    _main.OpenRestoreForBackup(SelectedSession.BackupRootPath);
                }
            },
            () => SelectedSession?.CanRestore == true);
    }

    public IReadOnlyList<HistoryStateFilterOption> StateFilters { get; }
    public ObservableCollection<BackupSessionItemViewModel> Sessions { get; } = [];

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand RescanCommand { get; }
    public AsyncRelayCommand AddFolderAndScanCommand { get; }
    public RelayCommand RestoreSelectedCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public HistoryStateFilterOption SelectedStateFilter
    {
        get => _selectedStateFilter;
        set
        {
            if (SetProperty(ref _selectedStateFilter, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public bool OnlyAvailable
    {
        get => _onlyAvailable;
        set
        {
            if (SetProperty(ref _onlyAvailable, value))
            {
                _ = ApplyFilterAsync();
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set => SetProperty(ref _isScanning, value);
    }

    public BackupSessionItemViewModel? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (SetProperty(ref _selectedSession, value))
            {
                RestoreSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? BannerMessage
    {
        get => _bannerMessage;
        private set => SetProperty(ref _bannerMessage, value);
    }

    public bool BannerIsError
    {
        get => _bannerIsError;
        private set => SetProperty(ref _bannerIsError, value);
    }

    public int DuplicateIdCount
    {
        get => _duplicateIdCount;
        private set => SetProperty(ref _duplicateIdCount, value);
    }

    public async Task LoadCachedAndFilterAsync() => await ApplyFilterAsync();

    public async Task ApplyFilterAsync()
    {
        var query = new BackupHistoryQuery(
            SearchText: SearchText,
            StateFilter: SelectedStateFilter.State,
            OnlyAvailable: OnlyAvailable ? true : null);

        var matches = await _services.DiscoveryService.SearchHistoryAsync(query);
        var currentPath = SelectedSession?.BackupRootPath;

        Sessions.Clear();
        foreach (var session in matches)
        {
            Sessions.Add(new BackupSessionItemViewModel(session));
        }

        DuplicateIdCount = Sessions.Count(s => s.IsDuplicateId);
        SelectedSession = currentPath is null
            ? Sessions.FirstOrDefault()
            : Sessions.FirstOrDefault(s => string.Equals(s.BackupRootPath, currentPath, StringComparison.OrdinalIgnoreCase))
              ?? Sessions.FirstOrDefault();
    }

    public async Task RescanAsync()
    {
        IsScanning = true;
        BannerMessage = null;
        BannerIsError = false;
        _main.SetStatus("Scanning drives and configured folders for backups...", isBusy: true);

        try
        {
            var result = await _services.DiscoveryService.RescanAndMergeHistoryAsync(
                _services.Settings.DefaultScanRoots,
                includeRemovableDrives: _services.Settings.IncludeRemovableDrives);

            await ApplyFilterAsync();

            var warnings = new List<string>();
            if (result.DuplicateBackupIds.Count > 0)
            {
                warnings.Add($"{result.DuplicateBackupIds.Count} duplicate Backup ID(s) detected");
            }
            if (result.UnreachableRoots.Count > 0)
            {
                warnings.Add($"{result.UnreachableRoots.Count} configured folder(s) unreachable");
            }

            if (warnings.Count > 0)
            {
                BannerMessage = $"Scan complete: {result.Sessions.Count} backup(s) tracked. Warning: {string.Join("; ", warnings)}.";
                BannerIsError = true;
            }
            else
            {
                BannerMessage = $"Scan complete: {result.Sessions.Count} backup session(s) found and validated.";
                BannerIsError = false;
            }

            _main.SetStatus($"History updated ({result.Sessions.Count} backup(s) tracked)");
        }
        catch (Exception ex)
        {
            BannerMessage = $"Scan failed: {ex.Message}";
            BannerIsError = true;
            _main.SetStatus("History scan failed", isError: true);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private async Task AddFolderAndScanAsync()
    {
        var folder = _services.DialogService.PickFolder("Select folder or drive containing backups");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!_services.Settings.DefaultScanRoots.Any(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase)))
        {
            _services.Settings.DefaultScanRoots.Add(folder);
            _services.SettingsStore.Save(_services.Settings);
            _main.SettingsViewModel.ReloadFromSettings();
        }

        await RescanAsync();
    }
}
