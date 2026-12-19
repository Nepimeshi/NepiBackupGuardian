using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Manifest;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;

namespace NepiBackupGuardian.App.ViewModels;

public enum RestoreItemSelectionMode
{
    All,
    Folders,
    Files
}

public sealed class SelectableRestoreItemViewModel : ObservableObject
{
    private bool _isSelected;
    private readonly Action _onChanged;

    public SelectableRestoreItemViewModel(
        string sourceRootId,
        string relativePath,
        string displayLabel,
        string subLabel,
        bool isFolder,
        Action onChanged)
    {
        SourceRootId = sourceRootId;
        RelativePath = relativePath;
        DisplayLabel = displayLabel;
        SubLabel = subLabel;
        IsFolder = isFolder;
        _onChanged = onChanged;
    }

    public string SourceRootId { get; }
    public string RelativePath { get; }
    public string DisplayLabel { get; }
    public string SubLabel { get; }
    public bool IsFolder { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _onChanged();
            }
        }
    }
}

public sealed class RestoreWizardViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private CancellationTokenSource? _restoreCts;

    private int _currentStep = 1; // 1=Backup, 2=Items, 3=Destination & Policy, 4=Progress
    private BackupSessionItemViewModel? _selectedBackup;
    private BackupManifest? _loadedManifest;
    private string? _manifestError;
    private bool _isLoadingBackups;

    private RestoreItemSelectionMode _selectionMode = RestoreItemSelectionMode.All;

    private string _targetDirectoryPath = string.Empty;
    private RestoreStructureMode _structureMode = RestoreStructureMode.PreserveSourceRootStructure;
    private RestoreConflictPolicy _conflictPolicy = RestoreConflictPolicy.Skip;
    private bool _confirmOverwrite;
    private bool _allowUnverifiedEntries;
    private RestorePreview? _preview;
    private string? _previewError;
    private bool _isPreviewing;

    private bool _isRunning;
    private bool _isCompleted;
    private double _progressPercent;
    private string _phaseLabel = "Preparing restore...";
    private string _currentFile = string.Empty;
    private string _progressCountsText = "0 / 0 files";
    private string _progressBytesText = "0 B / 0 B";
    private long _failedCount;
    private RestoreExecutionResult? _finalResult;
    private string? _fatalError;

    public RestoreWizardViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;

        RefreshBackupsCommand = new AsyncRelayCommand(RefreshBackupsAsync);
        BrowseBackupFolderCommand = new AsyncRelayCommand(BrowseBackupFolderAsync);
        BrowseTargetCommand = new RelayCommand(BrowseTarget);
        SetSelectionModeCommand = new RelayCommand<RestoreItemSelectionMode>(mode => SelectionMode = mode);
        RefreshPreviewCommand = new AsyncRelayCommand(RunPreviewAsync, () => !IsPreviewing && !IsRunning);
        NextStepCommand = new AsyncRelayCommand(GoNextAsync, CanGoNext);
        PreviousStepCommand = new RelayCommand(GoPrevious, () => CurrentStep is 2 or 3 && !IsRunning);
        StartRestoreCommand = new AsyncRelayCommand(RunRestoreAsync, CanStartRestore);
        CancelRestoreCommand = new RelayCommand(CancelRestore, () => IsRunning);
        StartNewRestoreCommand = new RelayCommand(ResetWizard);
    }

    public ObservableCollection<BackupSessionItemViewModel> AvailableBackups { get; } = [];
    public ObservableCollection<SelectableRestoreItemViewModel> SelectableFolders { get; } = [];
    public ObservableCollection<SelectableRestoreItemViewModel> SelectableFiles { get; } = [];
    public ObservableCollection<ActivityLogEntry> LogEntries { get; } = [];

    public AsyncRelayCommand RefreshBackupsCommand { get; }
    public AsyncRelayCommand BrowseBackupFolderCommand { get; }
    public RelayCommand BrowseTargetCommand { get; }
    public RelayCommand<RestoreItemSelectionMode> SetSelectionModeCommand { get; }
    public AsyncRelayCommand RefreshPreviewCommand { get; }
    public AsyncRelayCommand NextStepCommand { get; }
    public RelayCommand PreviousStepCommand { get; }
    public AsyncRelayCommand StartRestoreCommand { get; }
    public RelayCommand CancelRestoreCommand { get; }
    public RelayCommand StartNewRestoreCommand { get; }

    public int CurrentStep
    {
        get => _currentStep;
        private set
        {
            if (SetProperty(ref _currentStep, value))
            {
                OnPropertyChanged(nameof(IsStep1));
                OnPropertyChanged(nameof(IsStep2));
                OnPropertyChanged(nameof(IsStep3));
                OnPropertyChanged(nameof(IsStep4));
                OnPropertyChanged(nameof(IsStep1Done));
                OnPropertyChanged(nameof(IsStep2Done));
                OnPropertyChanged(nameof(IsStep3Done));
                NextStepCommand.RaiseCanExecuteChanged();
                PreviousStepCommand.RaiseCanExecuteChanged();
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool IsStep1Done => CurrentStep > 1;
    public bool IsStep2Done => CurrentStep > 2;
    public bool IsStep3Done => CurrentStep > 3 || (CurrentStep == 4 && IsCompleted && FinalResult?.Report.Status == RestoreSessionStatus.CompletedVerified);

    public bool IsLoadingBackups
    {
        get => _isLoadingBackups;
        private set => SetProperty(ref _isLoadingBackups, value);
    }

    public BackupSessionItemViewModel? SelectedBackup
    {
        get => _selectedBackup;
        set
        {
            if (SetProperty(ref _selectedBackup, value))
            {
                ManifestError = null;
                NextStepCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ManifestError
    {
        get => _manifestError;
        private set => SetProperty(ref _manifestError, value);
    }

    public RestoreItemSelectionMode SelectionMode
    {
        get => _selectionMode;
        set
        {
            if (SetProperty(ref _selectionMode, value))
            {
                OnPropertyChanged(nameof(IsModeAll));
                OnPropertyChanged(nameof(IsModeFolders));
                OnPropertyChanged(nameof(IsModeFiles));
                NextStepCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsModeAll => SelectionMode == RestoreItemSelectionMode.All;
    public bool IsModeFolders => SelectionMode == RestoreItemSelectionMode.Folders;
    public bool IsModeFiles => SelectionMode == RestoreItemSelectionMode.Files;

    public string TargetDirectoryPath
    {
        get => _targetDirectoryPath;
        set
        {
            if (SetProperty(ref _targetDirectoryPath, value))
            {
                Preview = null;
                PreviewError = null;
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsStructurePreserveRoot
    {
        get => _structureMode == RestoreStructureMode.PreserveSourceRootStructure;
        set
        {
            if (value)
            {
                _structureMode = RestoreStructureMode.PreserveSourceRootStructure;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsStructureRelative));
                Preview = null;
            }
        }
    }

    public bool IsStructureRelative
    {
        get => _structureMode == RestoreStructureMode.RelativeToTargetRoot;
        set
        {
            if (value)
            {
                _structureMode = RestoreStructureMode.RelativeToTargetRoot;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsStructurePreserveRoot));
                Preview = null;
            }
        }
    }

    public bool IsConflictSkip
    {
        get => _conflictPolicy == RestoreConflictPolicy.Skip;
        set
        {
            if (value)
            {
                SetConflictPolicy(RestoreConflictPolicy.Skip);
            }
        }
    }

    public bool IsConflictRename
    {
        get => _conflictPolicy == RestoreConflictPolicy.RenameWithSuffix;
        set
        {
            if (value)
            {
                SetConflictPolicy(RestoreConflictPolicy.RenameWithSuffix);
            }
        }
    }

    public bool IsConflictOverwrite
    {
        get => _conflictPolicy == RestoreConflictPolicy.Overwrite;
        set
        {
            if (value)
            {
                SetConflictPolicy(RestoreConflictPolicy.Overwrite);
            }
        }
    }

    private void SetConflictPolicy(RestoreConflictPolicy policy)
    {
        _conflictPolicy = policy;
        if (policy != RestoreConflictPolicy.Overwrite)
        {
            ConfirmOverwrite = false;
        }
        OnPropertyChanged(nameof(IsConflictSkip));
        OnPropertyChanged(nameof(IsConflictRename));
        OnPropertyChanged(nameof(IsConflictOverwrite));
        StartRestoreCommand.RaiseCanExecuteChanged();
    }

    public bool ConfirmOverwrite
    {
        get => _confirmOverwrite;
        set
        {
            if (SetProperty(ref _confirmOverwrite, value))
            {
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool AllowUnverifiedEntries
    {
        get => _allowUnverifiedEntries;
        set => SetProperty(ref _allowUnverifiedEntries, value);
    }

    public RestorePreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(PreviewSelectedText));
                OnPropertyChanged(nameof(PreviewSizeText));
                OnPropertyChanged(nameof(PreviewConflictsText));
                OnPropertyChanged(nameof(PreviewInvalidText));
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string PreviewSelectedText => Preview is null ? "—" : $"{Preview.SelectedFiles:N0}";
    public string PreviewSizeText => Preview is null ? "—" : AppServices.FormatBytes(Preview.TotalBytes);
    public string PreviewConflictsText => Preview is null ? "—" : $"{Preview.ConflictFiles:N0}";
    public string PreviewInvalidText => Preview is null ? "—" : $"{Preview.InvalidOrRejectedFiles + Preview.MissingSourceFiles:N0}";

    public string? PreviewError
    {
        get => _previewError;
        private set => SetProperty(ref _previewError, value);
    }

    public bool IsPreviewing
    {
        get => _isPreviewing;
        private set
        {
            if (SetProperty(ref _isPreviewing, value))
            {
                RefreshPreviewCommand.RaiseCanExecuteChanged();
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                CancelRestoreCommand.RaiseCanExecuteChanged();
                PreviousStepCommand.RaiseCanExecuteChanged();
                StartRestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsCompleted
    {
        get => _isCompleted;
        private set
        {
            if (SetProperty(ref _isCompleted, value))
            {
                OnPropertyChanged(nameof(IsStep3Done));
            }
        }
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string PhaseLabel
    {
        get => _phaseLabel;
        private set => SetProperty(ref _phaseLabel, value);
    }

    public string CurrentFile
    {
        get => _currentFile;
        private set => SetProperty(ref _currentFile, value);
    }

    public string ProgressCountsText
    {
        get => _progressCountsText;
        private set => SetProperty(ref _progressCountsText, value);
    }

    public string ProgressBytesText
    {
        get => _progressBytesText;
        private set => SetProperty(ref _progressBytesText, value);
    }

    public long FailedCount
    {
        get => _failedCount;
        private set => SetProperty(ref _failedCount, value);
    }

    public RestoreExecutionResult? FinalResult
    {
        get => _finalResult;
        private set
        {
            if (SetProperty(ref _finalResult, value))
            {
                OnPropertyChanged(nameof(FinalStatusHeading));
                OnPropertyChanged(nameof(FinalStatusDetails));
                OnPropertyChanged(nameof(FinalStatusKind));
                OnPropertyChanged(nameof(IsStep3Done));
            }
        }
    }

    public string? FatalError
    {
        get => _fatalError;
        private set
        {
            if (SetProperty(ref _fatalError, value))
            {
                OnPropertyChanged(nameof(FinalStatusHeading));
                OnPropertyChanged(nameof(FinalStatusDetails));
                OnPropertyChanged(nameof(FinalStatusKind));
            }
        }
    }

    public string FinalStatusHeading => FatalError is not null
        ? "Restore could not complete"
        : FinalResult?.Report.Status switch
        {
            RestoreSessionStatus.CompletedVerified => "Restore completed & verified",
            RestoreSessionStatus.Partial => "Restore completed partially",
            RestoreSessionStatus.Cancelled => "Restore cancelled",
            RestoreSessionStatus.SourceDisconnected => "Backup drive disconnected",
            RestoreSessionStatus.DestinationDisconnected => "Target drive disconnected",
            RestoreSessionStatus.Failed => "Restore failed",
            _ => "Restoring your files..."
        };

    public string FinalStatusDetails => FatalError is not null
        ? FatalError
        : FinalResult is null
            ? string.Empty
            : $"Restored & verified: {FinalResult.Report.Totals.RestoredVerifiedFiles:N0} • Skipped: {FinalResult.Report.Totals.SkippedFiles:N0} • Failed: {FinalResult.Report.Totals.FailedFiles:N0} • Rejected: {FinalResult.Report.Totals.RejectedFiles:N0}\nTarget: {FinalResult.Report.TargetDirectoryPath}";

    public string FinalStatusKind => FatalError is not null
        ? "Danger"
        : FinalResult?.Report.Status switch
        {
            RestoreSessionStatus.CompletedVerified => "Success",
            RestoreSessionStatus.Partial or RestoreSessionStatus.Cancelled => "Warning",
            RestoreSessionStatus.Failed or RestoreSessionStatus.SourceDisconnected or RestoreSessionStatus.DestinationDisconnected => "Danger",
            _ => "Info"
        };

    public async Task RefreshBackupsAsync()
    {
        IsLoadingBackups = true;
        try
        {
            var result = await _services.DiscoveryService.RescanAndMergeHistoryAsync(
                _services.Settings.DefaultScanRoots,
                includeRemovableDrives: _services.Settings.IncludeRemovableDrives);

            AvailableBackups.Clear();
            foreach (var session in result.Sessions.OrderByDescending(s => s.CreatedUtc ?? DateTimeOffset.MinValue))
            {
                AvailableBackups.Add(new BackupSessionItemViewModel(session));
            }

            if (SelectedBackup is null)
            {
                SelectedBackup = AvailableBackups.FirstOrDefault(b => b.CanRestore) ?? AvailableBackups.FirstOrDefault();
            }
        }
        finally
        {
            IsLoadingBackups = false;
        }
    }

    public async Task SelectBackupByPathAsync(string backupRootPath)
    {
        await RefreshBackupsAsync();
        var match = AvailableBackups.FirstOrDefault(b =>
            string.Equals(b.BackupRootPath, backupRootPath, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            SelectedBackup = match;
            if (match.CanRestore)
            {
                await LoadManifestForStep2Async();
            }
        }
    }

    private async Task BrowseBackupFolderAsync()
    {
        var picked = _services.DialogService.PickFolder("Select a backup folder containing manifest.json");
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        var result = await _services.DiscoveryService.RescanAndMergeHistoryAsync(
            _services.Settings.DefaultScanRoots.Concat([picked]),
            includeRemovableDrives: false,
            maxDepth: 1);

        AvailableBackups.Clear();
        foreach (var session in result.Sessions.OrderByDescending(s => s.CreatedUtc ?? DateTimeOffset.MinValue))
        {
            AvailableBackups.Add(new BackupSessionItemViewModel(session));
        }

        SelectedBackup = AvailableBackups.FirstOrDefault(b =>
            string.Equals(b.BackupRootPath, Path.GetFullPath(picked), StringComparison.OrdinalIgnoreCase));
    }

    private void BrowseTarget()
    {
        var picked = _services.DialogService.PickFolder("Select destination folder to restore files into", TargetDirectoryPath);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            TargetDirectoryPath = picked;
            _ = RunPreviewAsync();
        }
    }

    private bool CanGoNext() => CurrentStep switch
    {
        1 => SelectedBackup is { CanRestore: true },
        2 => SelectionMode == RestoreItemSelectionMode.All ||
             (SelectionMode == RestoreItemSelectionMode.Folders && SelectableFolders.Any(f => f.IsSelected)) ||
             (SelectionMode == RestoreItemSelectionMode.Files && SelectableFiles.Any(f => f.IsSelected)),
        _ => false
    };

    private async Task GoNextAsync()
    {
        if (CurrentStep == 1)
        {
            await LoadManifestForStep2Async();
        }
        else if (CurrentStep == 2)
        {
            CurrentStep = 3;
            if (!string.IsNullOrWhiteSpace(TargetDirectoryPath))
            {
                await RunPreviewAsync();
            }
        }
    }

    private async Task LoadManifestForStep2Async()
    {
        if (SelectedBackup is null)
        {
            return;
        }

        ManifestError = null;
        try
        {
            var manifest = await _services.BackupProgressStore.LoadProgressAsync(SelectedBackup.BackupRootPath);
            if (manifest is null)
            {
                ManifestError = "No manifest.json was found in the selected backup folder.";
                return;
            }

            var validation = ManifestValidator.ValidateForRestore(manifest);
            if (!validation.IsValid)
            {
                ManifestError = "Manifest failed security validation: " +
                                string.Join("; ", validation.Issues.Take(3).Select(i => $"{i.Field}: {i.Message}"));
                return;
            }

            _loadedManifest = manifest;
            PopulateSelectableItems(manifest);
            CurrentStep = 2;
        }
        catch (Exception ex)
        {
            ManifestError = $"Could not load manifest: {ex.Message}";
        }
    }

    private void PopulateSelectableItems(BackupManifest manifest)
    {
        SelectableFolders.Clear();
        SelectableFiles.Clear();

        var rootLookup = manifest.SourceRoots.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var folderKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in manifest.Files)
        {
            if (!rootLookup.TryGetValue(file.SourceRootId, out var root))
            {
                continue;
            }

            SelectableFiles.Add(new SelectableRestoreItemViewModel(
                file.SourceRootId,
                file.RelativePath,
                file.RelativePath,
                $"{root.DisplayName} • {AppServices.FormatBytes(file.SizeBytes)} • {file.Status}",
                isFolder: false,
                onChanged: () => NextStepCommand.RaiseCanExecuteChanged()));

            var dir = Path.GetDirectoryName(file.RelativePath.Replace('/', '\\'));
            if (!string.IsNullOrEmpty(dir))
            {
                var key = $"{file.SourceRootId}|{dir}";
                if (folderKeys.Add(key))
                {
                    SelectableFolders.Add(new SelectableRestoreItemViewModel(
                        file.SourceRootId,
                        dir,
                        dir,
                        $"Inside {root.DisplayName}",
                        isFolder: true,
                        onChanged: () => NextStepCommand.RaiseCanExecuteChanged()));
                }
            }
        }

        // Also offer top-level source roots when files exist directly at root
        foreach (var root in manifest.SourceRoots)
        {
            var key = $"{root.Id}|__ROOT__";
            if (folderKeys.Add(key))
            {
                var count = manifest.Files.Count(f => f.SourceRootId == root.Id);
                SelectableFolders.Insert(0, new SelectableRestoreItemViewModel(
                    root.Id,
                    string.Empty,
                    $"{root.DisplayName} (entire folder)",
                    $"{count:N0} file(s)",
                    isFolder: true,
                    onChanged: () => NextStepCommand.RaiseCanExecuteChanged()));
            }
        }
    }

    private RestoreSelection BuildSelection() => SelectionMode switch
    {
        RestoreItemSelectionMode.Folders => BuildFolderSelection(),
        RestoreItemSelectionMode.Files => RestoreSelection.ForFiles(
            SelectableFiles.Where(f => f.IsSelected).Select(f => new RestoreFileKey(f.SourceRootId, f.RelativePath))),
        _ => RestoreSelection.All()
    };

    private RestoreSelection BuildFolderSelection()
    {
        var selected = SelectableFolders.Where(f => f.IsSelected).ToList();
        var fullRoots = selected.Where(f => string.IsNullOrEmpty(f.RelativePath)).Select(f => f.SourceRootId).ToList();
        var subFolders = selected.Where(f => !string.IsNullOrEmpty(f.RelativePath))
            .Select(f => new RestoreFolderKey(f.SourceRootId, f.RelativePath)).ToList();

        if (fullRoots.Count > 0 && subFolders.Count == 0)
        {
            return RestoreSelection.ForSourceRoots(fullRoots);
        }

        return RestoreSelection.ForFolders(subFolders);
    }

    private RestoreRequest BuildRequest() => new(
        BackupRootPath: SelectedBackup!.BackupRootPath,
        TargetDirectoryPath: TargetDirectoryPath,
        Selection: BuildSelection(),
        ConflictPolicy: _conflictPolicy,
        ConfirmOverwrite: _conflictPolicy == RestoreConflictPolicy.Overwrite && ConfirmOverwrite,
        StructureMode: _structureMode,
        AllowUnverifiedSourceEntries: AllowUnverifiedEntries,
        RestoreReportDirectory: Path.Combine(_services.RestoreReportsRoot, $"run_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}"),
        ProgressPersistIntervalFiles: _services.Settings.ProgressPersistIntervalFiles,
        BufferSizeBytes: _services.Settings.BufferSizeBytes,
        SafetyMarginBytes: _services.Settings.SafetyMarginBytes,
        AppVersion: "1.0.0");

    private async Task RunPreviewAsync()
    {
        if (SelectedBackup is null || string.IsNullOrWhiteSpace(TargetDirectoryPath))
        {
            return;
        }

        IsPreviewing = true;
        PreviewError = null;
        Preview = null;

        try
        {
            if (RecursionGuard.IsDestinationInsideAnySource(TargetDirectoryPath, [SelectedBackup.BackupRootPath], out _))
            {
                PreviewError = "Target directory cannot be inside the backup directory.";
                return;
            }

            var preview = await _services.RestoreEngine.PreviewRestoreAsync(BuildRequest());
            Preview = preview;

            var health = _services.StorageInspector.InspectDestination(TargetDirectoryPath);
            var space = SpaceGuard.Evaluate(health, preview.TotalBytes, preview.LargestFileBytes, _services.Settings.SafetyMarginBytes);
            if (!space.HasSufficientSpace)
            {
                PreviewError = space.Warning ?? "Insufficient space at restore target.";
            }
        }
        catch (Exception ex)
        {
            PreviewError = ex.Message;
        }
        finally
        {
            IsPreviewing = false;
        }
    }

    private bool CanStartRestore()
    {
        if (IsRunning || IsPreviewing || SelectedBackup is null || string.IsNullOrWhiteSpace(TargetDirectoryPath))
        {
            return false;
        }

        if (_conflictPolicy == RestoreConflictPolicy.Overwrite && !ConfirmOverwrite)
        {
            return false;
        }

        return PreviewError is null && CurrentStep == 3;
    }

    private async Task RunRestoreAsync()
    {
        if (!CanStartRestore())
        {
            return;
        }

        CurrentStep = 4;
        IsRunning = true;
        IsCompleted = false;
        FatalError = null;
        FinalResult = null;
        ProgressPercent = 0;
        FailedCount = 0;
        CurrentFile = string.Empty;
        ProgressCountsText = "0 / 0 files";
        ProgressBytesText = "0 B / 0 B";
        PhaseLabel = "Validating manifest and target...";
        LogEntries.Clear();
        _restoreCts = new CancellationTokenSource();

        _main.SetStatus("Restore in progress...", isBusy: true);
        var progress = new Progress<RestoreProgressReport>(OnRestoreProgress);

        try
        {
            AddLog("Starting manifest validation and pre-restore verification...", "Info");
            var result = await _services.RestoreEngine.ExecuteRestoreAsync(BuildRequest(), progress, _restoreCts.Token);
            FinalResult = result;
            var rTotals = result.Report.Totals;
            if (result.Report.Status == RestoreSessionStatus.CompletedVerified)
            {
                ProgressPercent = 100;
            }
            else if (rTotals.SelectedFiles > 0)
            {
                ProgressPercent = Math.Clamp((double)rTotals.RestoredVerifiedFiles / rTotals.SelectedFiles * 100.0, 0, 99);
            }
            ProgressCountsText = $"{rTotals.RestoredVerifiedFiles:N0} / {rTotals.SelectedFiles:N0} files";
            AddLog(FinalStatusHeading, result.Report.Status == RestoreSessionStatus.CompletedVerified ? "Success" : "Warning");

            _main.SetStatus(
                FinalStatusHeading,
                isBusy: false,
                isError: result.Report.Status is RestoreSessionStatus.Failed or RestoreSessionStatus.SourceDisconnected or RestoreSessionStatus.DestinationDisconnected,
                isWarning: result.Report.Status is RestoreSessionStatus.Cancelled or RestoreSessionStatus.Partial);
        }
        catch (Exception ex)
        {
            FatalError = ex.Message;
            AddLog($"Error: {ex.Message}", "Error");
            _main.SetStatus("Restore failed", isError: true);
        }
        finally
        {
            _restoreCts?.Dispose();
            _restoreCts = null;
            IsRunning = false;
            IsCompleted = true;
            PhaseLabel = FinalStatusHeading;
        }
    }

    private void OnRestoreProgress(RestoreProgressReport report)
    {
        Mvvm.DispatchHelper.InvokeOnUiThread(() =>
        {
            PhaseLabel = report.Phase switch
            {
                RestorePhase.ValidatingManifest => "Validating backup manifest...",
                RestorePhase.Previewing => "Preparing restore plan...",
                RestorePhase.Restoring => "Verifying and restoring files...",
                RestorePhase.Finalizing => "Saving restore report...",
                RestorePhase.Completed => "Finishing restore session...",
                _ => report.Phase.ToString()
            };

            if (report.Phase == RestorePhase.Restoring)
            {
                CurrentFile = report.CurrentFile ?? string.Empty;
                FailedCount = report.FailedFiles;
                ProgressCountsText = $"{report.ProcessedFiles:N0} / {report.TotalFiles:N0} files";
                ProgressBytesText = $"{AppServices.FormatBytes(report.ProcessedBytes)} / {AppServices.FormatBytes(report.TotalBytes)}";

                if (report.TotalFiles > 0)
                {
                    ProgressPercent = Math.Clamp((double)report.ProcessedFiles / report.TotalFiles * 100.0, 0, 99);
                }
            }
        });
    }

    private void GoPrevious()
    {
        if (CurrentStep > 1 && !IsRunning)
        {
            CurrentStep--;
        }
    }

    private void CancelRestore()
    {
        if (_restoreCts is not null && !_restoreCts.IsCancellationRequested)
        {
            AddLog("Cancellation requested — stopping safely...", "Warning");
            _restoreCts.Cancel();
        }
    }

    private void ResetWizard()
    {
        if (IsRunning)
        {
            return;
        }

        CurrentStep = 1;
        Preview = null;
        PreviewError = null;
        ManifestError = null;
        FatalError = null;
        FinalResult = null;
        IsCompleted = false;
        ConfirmOverwrite = false;
        LogEntries.Clear();
        _ = RefreshBackupsAsync();
        _main.SetStatus("Ready to protect your files");
    }

    private void AddLog(string message, string kind)
    {
        void Append() => LogEntries.Add(new ActivityLogEntry { Message = message, Kind = kind });
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            d.Invoke(Append);
        }
        else
        {
            Append();
        }
    }
}
