using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;

namespace NepiBackupGuardian.App.ViewModels;

public enum AppPage
{
    Home,
    Backup,
    Restore,
    History,
    Settings
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _services;
    private AppPage _currentPage = AppPage.Home;
    private ObservableObject? _currentViewModel;
    private string _statusMessage = "Ready to protect your files";
    private bool _isStatusBusy;
    private bool _isStatusWarning;
    private bool _isStatusError;

    public MainViewModel() : this(new AppServices())
    {
    }

    public MainViewModel(AppServices services)
    {
        _services = services;

        NavigateCommand = new RelayCommand<AppPage>(NavigateTo);

        HomeViewModel = new HomeViewModel(services, this);
        HistoryViewModel = new HistoryViewModel(services, this);
        SettingsViewModel = new SettingsViewModel(services, this);
        BackupWizardViewModel = new BackupWizardViewModel(services, this);
        RestoreWizardViewModel = new RestoreWizardViewModel(services, this);

        _currentViewModel = HomeViewModel;
    }

    public HomeViewModel HomeViewModel { get; }
    public BackupWizardViewModel BackupWizardViewModel { get; }
    public RestoreWizardViewModel RestoreWizardViewModel { get; }
    public HistoryViewModel HistoryViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    public RelayCommand<AppPage> NavigateCommand { get; }

    public AppPage CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (SetProperty(ref _currentPage, value))
            {
                OnPropertyChanged(nameof(IsHomeSelected));
                OnPropertyChanged(nameof(IsBackupSelected));
                OnPropertyChanged(nameof(IsRestoreSelected));
                OnPropertyChanged(nameof(IsHistorySelected));
                OnPropertyChanged(nameof(IsSettingsSelected));
            }
        }
    }

    public bool IsHomeSelected => CurrentPage == AppPage.Home;
    public bool IsBackupSelected => CurrentPage == AppPage.Backup;
    public bool IsRestoreSelected => CurrentPage == AppPage.Restore;
    public bool IsHistorySelected => CurrentPage == AppPage.History;
    public bool IsSettingsSelected => CurrentPage == AppPage.Settings;

    public ObservableObject? CurrentViewModel
    {
        get => _currentViewModel;
        private set => SetProperty(ref _currentViewModel, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsStatusBusy
    {
        get => _isStatusBusy;
        set => SetProperty(ref _isStatusBusy, value);
    }

    public bool IsStatusWarning
    {
        get => _isStatusWarning;
        set => SetProperty(ref _isStatusWarning, value);
    }

    public bool IsStatusError
    {
        get => _isStatusError;
        set => SetProperty(ref _isStatusError, value);
    }

    public void SetStatus(string message, bool isBusy = false, bool isError = false, bool isWarning = false)
    {
        StatusMessage = message;
        IsStatusBusy = isBusy;
        IsStatusError = isError;
        IsStatusWarning = isWarning;
    }

    public void NavigateTo(AppPage page)
    {
        CurrentPage = page;
        CurrentViewModel = page switch
        {
            AppPage.Home => HomeViewModel,
            AppPage.Backup => BackupWizardViewModel,
            AppPage.Restore => RestoreWizardViewModel,
            AppPage.History => HistoryViewModel,
            AppPage.Settings => SettingsViewModel,
            _ => HomeViewModel
        };

        if (page == AppPage.Home)
        {
            _ = HomeViewModel.RefreshAsync();
        }
        else if (page == AppPage.History)
        {
            _ = HistoryViewModel.LoadCachedAndFilterAsync();
        }
        else if (page == AppPage.Restore && RestoreWizardViewModel.CurrentStep == 1)
        {
            _ = RestoreWizardViewModel.RefreshBackupsAsync();
        }
    }

    public void OpenRestoreForBackup(string backupRootPath)
    {
        NavigateTo(AppPage.Restore);
        _ = RestoreWizardViewModel.SelectBackupByPathAsync(backupRootPath);
    }
}
