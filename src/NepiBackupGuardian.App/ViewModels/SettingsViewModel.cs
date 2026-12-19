using System.Collections.ObjectModel;
using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;

namespace NepiBackupGuardian.App.ViewModels;

public sealed record NamedIntOption(string Label, int Value);
public sealed record NamedLongOption(string Label, long Value);

public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private bool _includeRemovableDrives;
    private bool _includeMachineMetadata;
    private NamedIntOption _selectedBufferOption;
    private NamedLongOption _selectedMarginOption;
    private NamedIntOption _selectedPersistInterval;
    private string? _selectedScanRoot;
    private string? _feedbackMessage;

    public SettingsViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;

        BufferOptions =
        [
            new("64 KB (lowest memory)", 64 * 1024),
            new("256 KB", 256 * 1024),
            new("1 MB (recommended)", 1024 * 1024),
            new("4 MB (fastest on SSDs)", 4 * 1024 * 1024)
        ];

        MarginOptions =
        [
            new("64 MB", 64L * 1024 * 1024),
            new("256 MB (recommended)", 256L * 1024 * 1024),
            new("512 MB", 512L * 1024 * 1024),
            new("1 GB", 1024L * 1024 * 1024)
        ];

        PersistIntervalOptions =
        [
            new("Every file (maximum safety)", 1),
            new("Every 10 files", 10),
            new("Every 25 files (recommended)", 25),
            new("Every 100 files", 100)
        ];

        _selectedBufferOption = BufferOptions[2];
        _selectedMarginOption = MarginOptions[1];
        _selectedPersistInterval = PersistIntervalOptions[2];

        AddScanRootCommand = new RelayCommand(AddScanRoot);
        RemoveScanRootCommand = new RelayCommand(RemoveScanRoot, () => SelectedScanRoot is not null);
        SaveCommand = new RelayCommand(Save);

        ReloadFromSettings();
    }

    public IReadOnlyList<NamedIntOption> BufferOptions { get; }
    public IReadOnlyList<NamedLongOption> MarginOptions { get; }
    public IReadOnlyList<NamedIntOption> PersistIntervalOptions { get; }
    public ObservableCollection<string> ScanRoots { get; } = [];

    public RelayCommand AddScanRootCommand { get; }
    public RelayCommand RemoveScanRootCommand { get; }
    public RelayCommand SaveCommand { get; }

    public string SettingsPath => _services.SettingsStore.SettingsFilePath;
    public string CatalogPath => _services.HistoryCatalogPath;
    public string MotionPreferenceSummary => Motion.MotionService.AnimationsEnabled
        ? "Enabled (following Windows animation setting)"
        : "Reduced (following Windows reduced-motion setting)";

    public bool IncludeRemovableDrives
    {
        get => _includeRemovableDrives;
        set => SetProperty(ref _includeRemovableDrives, value);
    }

    public bool IncludeMachineMetadata
    {
        get => _includeMachineMetadata;
        set => SetProperty(ref _includeMachineMetadata, value);
    }

    public NamedIntOption SelectedBufferOption
    {
        get => _selectedBufferOption;
        set => SetProperty(ref _selectedBufferOption, value);
    }

    public NamedLongOption SelectedMarginOption
    {
        get => _selectedMarginOption;
        set => SetProperty(ref _selectedMarginOption, value);
    }

    public NamedIntOption SelectedPersistInterval
    {
        get => _selectedPersistInterval;
        set => SetProperty(ref _selectedPersistInterval, value);
    }

    public string? SelectedScanRoot
    {
        get => _selectedScanRoot;
        set
        {
            if (SetProperty(ref _selectedScanRoot, value))
            {
                RemoveScanRootCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? FeedbackMessage
    {
        get => _feedbackMessage;
        private set => SetProperty(ref _feedbackMessage, value);
    }

    public void ReloadFromSettings()
    {
        var s = _services.Settings;
        ScanRoots.Clear();
        foreach (var root in s.DefaultScanRoots)
        {
            ScanRoots.Add(root);
        }

        IncludeRemovableDrives = s.IncludeRemovableDrives;
        IncludeMachineMetadata = s.IncludeMachineMetadata;
        SelectedBufferOption = BufferOptions.FirstOrDefault(o => o.Value == s.BufferSizeBytes) ?? BufferOptions[2];
        SelectedMarginOption = MarginOptions.FirstOrDefault(o => o.Value == s.SafetyMarginBytes) ?? MarginOptions[1];
        SelectedPersistInterval = PersistIntervalOptions.FirstOrDefault(o => o.Value == s.ProgressPersistIntervalFiles) ?? PersistIntervalOptions[2];
    }

    private void AddScanRoot()
    {
        var folder = _services.DialogService.PickFolder("Add default backup scan location");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!ScanRoots.Any(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase)))
        {
            ScanRoots.Add(folder);
        }
    }

    private void RemoveScanRoot()
    {
        if (SelectedScanRoot is not null)
        {
            ScanRoots.Remove(SelectedScanRoot);
            SelectedScanRoot = null;
        }
    }

    private void Save()
    {
        _services.Settings = new AppSettings
        {
            DefaultScanRoots = ScanRoots.ToList(),
            IncludeRemovableDrives = IncludeRemovableDrives,
            IncludeMachineMetadata = IncludeMachineMetadata,
            BufferSizeBytes = SelectedBufferOption.Value,
            SafetyMarginBytes = SelectedMarginOption.Value,
            ProgressPersistIntervalFiles = SelectedPersistInterval.Value
        };

        _services.SettingsStore.Save(_services.Settings);
        FeedbackMessage = $"Settings saved at {DateTime.Now:h:mm:ss tt}.";
        _main.SetStatus("Settings saved");
    }
}
