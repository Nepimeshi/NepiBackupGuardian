using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using NepiBackupGuardian.App.Mvvm;
using NepiBackupGuardian.App.Services;
using NepiBackupGuardian.Core.Engine;
using NepiBackupGuardian.Core.Models;
using NepiBackupGuardian.Core.Security;

namespace NepiBackupGuardian.App.ViewModels;

public sealed class SelectableFolderViewModel : ObservableObject
{
    private bool _isSelected;
    private readonly Action _onChanged;

    public SelectableFolderViewModel(DiscoveredFolder folder, bool isSelected, Action onChanged)
    {
        Folder = folder;
        _isSelected = isSelected && folder.Exists;
        _onChanged = onChanged;
    }

    public DiscoveredFolder Folder { get; }
    public string DisplayName => Folder.DisplayName;
    public string FolderPath => Folder.Path;
    public bool Exists => Folder.Exists;
    public bool IsCustom => Folder.IsCustom;
    public string AvailabilityText => Folder.Exists ? (Folder.IsCustom ? "Custom folder" : "Ready") : "Folder not found";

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

public sealed class OversizedFileItemViewModel : ObservableObject
{
    private bool _isIncluded = true;
    private readonly Action _onChanged;

    public OversizedFileItemViewModel(OversizedFileInfo info, Action onChanged)
    {
        Info = info;
        _onChanged = onChanged;
    }

    public OversizedFileInfo Info { get; }
    public string RelativePath => Info.RelativePath;
    public string FullPath => Info.FullPath;
    public string SizeText => $"{AppServices.FormatBytes(Info.SizeBytes)} ({Info.SizeBytes:N0} bytes)";

    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (SetProperty(ref _isIncluded, value))
            {
                _onChanged();
            }
        }
    }
}

public sealed class ActivityLogEntry
{
    public string Timestamp { get; init; } = DateTime.Now.ToString("h:mm:ss tt");
    public string Message { get; init; } = string.Empty;
    public string Kind { get; init; } = "Info"; // Info, Success, Warning, Error
}

public sealed class BackupWizardViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private CancellationTokenSource? _backupCts;
    private Stopwatch? _stopwatch;
    private BackupPhase? _lastLoggedPhase;

    private int _currentStep = 1; // 1=Files, 2=Destination, 3=Review, 4=Progress
    private string _destinationPath = string.Empty;
    private string _customFolderName = string.Empty;
    private string? _overlapWarning;
    private string? _destinationStatusMessage;
    private bool _destinationIsValid;
    private string _destinationFreeSpaceText = "—";
    private string _destinationFormatText = "—";

    private bool _isScanningPreview;
    private string _scanStatusText = string.Empty;
    private BackupPreview? _preview;
    private string? _reviewErrorMessage;
    private bool _canStartBackup;

    private bool _isRunning;
    private bool _isCompleted;
    private double _progressPercent;
    private string _phaseLabel = "Preparing...";
    private string _currentFile = string.Empty;
    private string _progressCountsText = "0 / 0 files";
    private string _progressBytesText = "0 B / 0 B";
    private string _speedText = "Calculating...";
    private string _etaText = "Calculating...";
    private long _failedCount;
    private BackupExecutionResult? _finalResult;
    private string? _fatalError;

    public BackupWizardViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;

        AddCustomFolderCommand = new RelayCommand(AddCustomFolder);
        RemoveCustomFolderCommand = new RelayCommand<SelectableFolderViewModel>(RemoveCustomFolder);
        BrowseDestinationCommand = new RelayCommand(BrowseDestination);
        NextStepCommand = new AsyncRelayCommand(GoNextAsync, CanGoNext);
        PreviousStepCommand = new RelayCommand(GoPrevious, () => CurrentStep is 2 or 3 && !IsRunning);
        RefreshPreviewCommand = new AsyncRelayCommand(RunPreviewAsync, () => !IsScanningPreview && !IsRunning);
        StartBackupCommand = new AsyncRelayCommand(RunBackupAsync, () => CanStartBackup && !IsRunning);
        CancelBackupCommand = new RelayCommand(CancelBackup, () => IsRunning);
        StartNewBackupCommand = new RelayCommand(ResetWizard);
        ViewHistoryCommand = new RelayCommand(() => _main.NavigateTo(AppPage.History));

        LoadDiscoveredFolders();
    }

    public ObservableCollection<SelectableFolderViewModel> Folders { get; } = [];
    public ObservableCollection<ActivityLogEntry> LogEntries { get; } = [];
    public ObservableCollection<string> PreviewWarnings { get; } = [];
    public ObservableCollection<OversizedFileItemViewModel> OversizedFiles { get; } = [];

    public RelayCommand AddCustomFolderCommand { get; }
    public RelayCommand<SelectableFolderViewModel> RemoveCustomFolderCommand { get; }
    public RelayCommand BrowseDestinationCommand { get; }
    public AsyncRelayCommand NextStepCommand { get; }
    public RelayCommand PreviousStepCommand { get; }
    public AsyncRelayCommand RefreshPreviewCommand { get; }
    public AsyncRelayCommand StartBackupCommand { get; }
    public RelayCommand CancelBackupCommand { get; }
    public RelayCommand StartNewBackupCommand { get; }
    public RelayCommand ViewHistoryCommand { get; }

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
            }
        }
    }

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool IsStep1Done => CurrentStep > 1;
    public bool IsStep2Done => CurrentStep > 2;
    public bool IsStep3Done => CurrentStep > 3 || (CurrentStep == 4 && IsCompleted && FinalResult?.Manifest.Status == BackupJobStatus.CompletedVerified);

    public int SelectedFolderCount => Folders.Count(f => f.IsSelected);
    public string SelectedFoldersSummary => $"{SelectedFolderCount} folder(s) selected";

    public string? OverlapWarning
    {
        get => _overlapWarning;
        private set => SetProperty(ref _overlapWarning, value);
    }

    public string DestinationPath
    {
        get => _destinationPath;
        set
        {
            if (SetProperty(ref _destinationPath, value))
            {
                ValidateDestination();
            }
        }
    }

    public string CustomFolderName
    {
        get => _customFolderName;
        set => SetProperty(ref _customFolderName, value);
    }

    public string? DestinationStatusMessage
    {
        get => _destinationStatusMessage;
        private set => SetProperty(ref _destinationStatusMessage, value);
    }

    public bool DestinationIsValid
    {
        get => _destinationIsValid;
        private set
        {
            if (SetProperty(ref _destinationIsValid, value))
            {
                NextStepCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string DestinationFreeSpaceText
    {
        get => _destinationFreeSpaceText;
        private set => SetProperty(ref _destinationFreeSpaceText, value);
    }

    public string DestinationFormatText
    {
        get => _destinationFormatText;
        private set => SetProperty(ref _destinationFormatText, value);
    }

    public bool IsScanningPreview
    {
        get => _isScanningPreview;
        private set
        {
            if (SetProperty(ref _isScanningPreview, value))
            {
                RefreshPreviewCommand.RaiseCanExecuteChanged();
                NextStepCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ScanStatusText
    {
        get => _scanStatusText;
        private set => SetProperty(ref _scanStatusText, value);
    }

    public BackupPreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(PreviewFileCountText));
                OnPropertyChanged(nameof(PreviewTotalSizeText));
                OnPropertyChanged(nameof(PreviewSkippedCountText));
                OnPropertyChanged(nameof(PreviewInaccessibleCountText));
            }
        }
    }

    public string PreviewFileCountText => Preview is null ? "—" : $"{Preview.TotalFiles:N0}";
    public string PreviewTotalSizeText => Preview is null ? "—" : AppServices.FormatBytes(Preview.TotalBytes);
    public string PreviewSkippedCountText => Preview is null ? "—" : $"{Preview.SkippedEntries.Count:N0}";
    public string PreviewInaccessibleCountText => Preview is null ? "—" : $"{Preview.InaccessibleCount:N0}";

    public string? ReviewErrorMessage
    {
        get => _reviewErrorMessage;
        private set => SetProperty(ref _reviewErrorMessage, value);
    }

    public bool CanStartBackup
    {
        get => _canStartBackup;
        private set
        {
            if (SetProperty(ref _canStartBackup, value))
            {
                StartBackupCommand.RaiseCanExecuteChanged();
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
                CancelBackupCommand.RaiseCanExecuteChanged();
                PreviousStepCommand.RaiseCanExecuteChanged();
                StartBackupCommand.RaiseCanExecuteChanged();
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

    public string SpeedText
    {
        get => _speedText;
        private set => SetProperty(ref _speedText, value);
    }

    public string EtaText
    {
        get => _etaText;
        private set => SetProperty(ref _etaText, value);
    }

    public long FailedCount
    {
        get => _failedCount;
        private set => SetProperty(ref _failedCount, value);
    }

    public BackupExecutionResult? FinalResult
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
        ? "Backup could not complete"
        : FinalResult?.Manifest.Status switch
        {
            BackupJobStatus.CompletedVerified => "Backup completed & verified",
            BackupJobStatus.CompletedWithErrors => "Backup completed with errors",
            BackupJobStatus.CompletedUnverified => "Backup completed (unverified)",
            BackupJobStatus.Cancelled => "Backup cancelled",
            BackupJobStatus.DestinationDisconnected => "Destination drive disconnected",
            BackupJobStatus.Failed => "Backup failed",
            _ => "Backing up your files..."
        };

    public string FinalStatusDetails => FatalError is not null
        ? FatalError
        : FinalResult is null
            ? string.Empty
            : $"Verified: {FinalResult.Manifest.Totals.VerifiedFiles:N0} of {FinalResult.Manifest.Totals.DiscoveredFiles:N0} files • Failed: {FinalResult.Manifest.Totals.FailedFiles:N0} • Changed during copy: {FinalResult.Manifest.Totals.SourceChangedFiles:N0} • Skipped: {FinalResult.Manifest.Totals.SkippedFiles:N0}\nSaved to: {FinalResult.BackupRootPath}";

    public string FinalStatusKind => FatalError is not null
        ? "Danger"
        : FinalResult?.Manifest.Status switch
        {
            BackupJobStatus.CompletedVerified => "Success",
            BackupJobStatus.CompletedWithErrors or BackupJobStatus.CompletedUnverified or BackupJobStatus.Cancelled => "Warning",
            BackupJobStatus.DestinationDisconnected or BackupJobStatus.Failed => "Danger",
            _ => "Info"
        };

    private void LoadDiscoveredFolders()
    {
        Folders.Clear();
        foreach (var folder in _services.FolderDiscovery.DiscoverStandardFolders())
        {
            Folders.Add(new SelectableFolderViewModel(folder, isSelected: folder.Exists, OnFolderSelectionChanged));
        }

        OnFolderSelectionChanged();
    }

    private void OnFolderSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedFolderCount));
        OnPropertyChanged(nameof(SelectedFoldersSummary));

        var selectedPaths = GetSelectedSourcePaths();
        var overlaps = SourceOverlapGuard.FindOverlaps(selectedPaths);
        OverlapWarning = overlaps.Count == 0
            ? null
            : $"{overlaps.Count} overlapping/nested folder selection(s) detected. Nested folders will be deduplicated automatically during scan.";

        if (!string.IsNullOrWhiteSpace(DestinationPath))
        {
            ValidateDestination();
        }

        NextStepCommand.RaiseCanExecuteChanged();
    }

    private List<string> GetSelectedSourcePaths() =>
        Folders.Where(f => f.IsSelected && f.Exists).Select(f => f.FolderPath).ToList();

    private void AddCustomFolder()
    {
        var picked = _services.DialogService.PickFolder("Select a custom folder to back up");
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        if (Folders.Any(f => string.Equals(f.FolderPath, Path.GetFullPath(picked), StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var custom = _services.FolderDiscovery.CreateCustomFolderSelection(picked);
        Folders.Add(new SelectableFolderViewModel(custom, isSelected: true, OnFolderSelectionChanged));
        OnFolderSelectionChanged();
    }

    private void RemoveCustomFolder(SelectableFolderViewModel? item)
    {
        if (item is { IsCustom: true })
        {
            Folders.Remove(item);
            OnFolderSelectionChanged();
        }
    }

    private void BrowseDestination()
    {
        var picked = _services.DialogService.PickFolder("Select backup destination folder or external drive", DestinationPath);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            DestinationPath = picked;
        }
    }

    private void ValidateDestination()
    {
        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            DestinationIsValid = false;
            DestinationStatusMessage = null;
            DestinationFreeSpaceText = "—";
            DestinationFormatText = "—";
            return;
        }

        var selectedSources = GetSelectedSourcePaths();
        if (RecursionGuard.IsDestinationInsideAnySource(DestinationPath, selectedSources, out var conflicting))
        {
            DestinationIsValid = false;
            DestinationStatusMessage = $"Recursive backup blocked: destination cannot be inside '{conflicting}'.";
            DestinationFreeSpaceText = "—";
            DestinationFormatText = "—";
            return;
        }

        var health = _services.StorageInspector.InspectDestination(DestinationPath);
        DestinationFreeSpaceText = health.FreeBytes.HasValue ? AppServices.FormatBytes(health.FreeBytes.Value) : "—";
        DestinationFormatText = health.FileSystemFormat ?? "—";

        if (!health.IsAccessible || !health.IsWritable)
        {
            DestinationIsValid = false;
            DestinationStatusMessage = health.Error ?? "Destination is not accessible or writable.";
            return;
        }

        DestinationIsValid = true;
        DestinationStatusMessage = string.Equals(health.FileSystemFormat, "FAT32", StringComparison.OrdinalIgnoreCase)
            ? "Destination is writable. Note: FAT32 cannot store single files larger than 4 GB."
            : "Destination is accessible and writable.";
    }

    private bool CanGoNext() => CurrentStep switch
    {
        1 => SelectedFolderCount > 0,
        2 => DestinationIsValid,
        _ => false
    };

    private async Task GoNextAsync()
    {
        if (CurrentStep == 1)
        {
            CurrentStep = 2;
            ValidateDestination();
        }
        else if (CurrentStep == 2)
        {
            CurrentStep = 3;
            await RunPreviewAsync();
        }
    }

    private void GoPrevious()
    {
        if (CurrentStep > 1 && !IsRunning)
        {
            CurrentStep--;
        }
    }

    private async Task RunPreviewAsync()
    {
        IsScanningPreview = true;
        CanStartBackup = false;
        ReviewErrorMessage = null;
        PreviewWarnings.Clear();
        OversizedFiles.Clear();
        Preview = null;
        ScanStatusText = "Scanning selected folders...";
        _main.SetStatus("Scanning files for backup preview...", isBusy: true);

        try
        {
            var scanProgress = new Progress<BackupScanProgress>(p =>
            {
                ScanStatusText = $"Discovered {p.FilesDiscovered:N0} files ({AppServices.FormatBytes(p.TotalBytes)})...";
            });

            var preview = await _services.BackupEngine.ScanAndPreviewAsync(GetSelectedSourcePaths(), scanProgress);
            Preview = preview;

            if (preview.Overlaps.Count > 0)
            {
                PreviewWarnings.Add($"{preview.Overlaps.Count} overlapping source folder(s) detected and deduplicated.");
            }

            if (preview.InaccessibleCount > 0)
            {
                PreviewWarnings.Add($"{preview.InaccessibleCount} inaccessible item(s) will be recorded as skipped.");
            }

            var reparseCount = preview.SkippedEntries.Count(s => s.Reason == SkipReason.ReparsePointSkipped);
            if (reparseCount > 0)
            {
                PreviewWarnings.Add($"{reparseCount} symbolic link / reparse point(s) will be skipped for safety.");
            }

            var health = _services.StorageInspector.InspectDestination(DestinationPath);
            var oversized = SpaceGuard.FindOversizedFilesForFat32(
                preview.Files.Select(f => (f.FullPath, f.RelativePath, f.SizeBytes)),
                health.FileSystemFormat);

            foreach (var info in oversized)
            {
                OversizedFiles.Add(new OversizedFileItemViewModel(info, ReevaluateReviewEligibility));
            }

            ReevaluateReviewEligibility();
            ScanStatusText = $"Scan complete: {preview.TotalFiles:N0} files ({AppServices.FormatBytes(preview.TotalBytes)})";
            _main.SetStatus("Backup preview ready");
        }
        catch (Exception ex)
        {
            ReviewErrorMessage = $"Preview failed: {ex.Message}";
            CanStartBackup = false;
            _main.SetStatus("Backup preview failed", isError: true);
        }
        finally
        {
            IsScanningPreview = false;
        }
    }

    private void ReevaluateReviewEligibility()
    {
        if (Preview is null)
        {
            CanStartBackup = false;
            return;
        }

        var excluded = OversizedFiles.Where(o => !o.IsIncluded).Select(o => o.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeFiles = Preview.Files.Where(f => !excluded.Contains(f.FullPath)).ToList();
        var activeTotalBytes = activeFiles.Sum(f => f.SizeBytes);
        var activeLargest = activeFiles.Count > 0 ? activeFiles.Max(f => f.SizeBytes) : 0;

        var health = _services.StorageInspector.InspectDestination(DestinationPath);
        var space = SpaceGuard.Evaluate(health, activeTotalBytes, activeLargest, _services.Settings.SafetyMarginBytes);

        if (!space.HasSufficientSpace)
        {
            ReviewErrorMessage = space.HasFat32OversizedFile
                ? $"FAT32 limit ({SpaceGuard.Fat32MaxFileSizeBytes:N0} bytes) exceeded. Uncheck the oversized file(s) below or choose an NTFS/exFAT destination."
                : space.Warning;
            CanStartBackup = false;
        }
        else
        {
            ReviewErrorMessage = null;
            CanStartBackup = true;
        }
    }

    private async Task RunBackupAsync()
    {
        if (IsRunning)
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
        SpeedText = "Calculating...";
        EtaText = "Calculating...";
        PhaseLabel = "Validating destination...";
        LogEntries.Clear();
        _lastLoggedPhase = null;
        _backupCts = new CancellationTokenSource();
        _stopwatch = Stopwatch.StartNew();

        _main.SetStatus("Backup in progress...", isBusy: true);

        var progress = new Progress<BackupProgressReport>(OnBackupProgress);

        try
        {
            var excludedFiles = OversizedFiles.Where(o => !o.IsIncluded).Select(o => o.FullPath).ToList();
            var request = new BackupRequest(
                SourcePaths: GetSelectedSourcePaths(),
                DestinationParentPath: DestinationPath,
                CustomBackupFolderName: string.IsNullOrWhiteSpace(CustomFolderName) ? null : CustomFolderName.Trim(),
                IncludeMachineMetadata: _services.Settings.IncludeMachineMetadata,
                AppVersion: "1.0.0",
                ProgressPersistIntervalFiles: _services.Settings.ProgressPersistIntervalFiles,
                BufferSizeBytes: _services.Settings.BufferSizeBytes,
                SafetyMarginBytes: _services.Settings.SafetyMarginBytes,
                ExcludedFilePaths: excludedFiles.Count > 0 ? excludedFiles : null);

            var result = await _services.BackupEngine.ExecuteBackupAsync(request, progress, _backupCts.Token);
            FinalResult = result;
            var totals = result.Manifest.Totals;
            if (result.Manifest.Status == BackupJobStatus.CompletedVerified)
            {
                ProgressPercent = 100;
            }
            else if (totals.DiscoveredFiles > 0)
            {
                ProgressPercent = Math.Clamp((double)totals.VerifiedFiles / totals.DiscoveredFiles * 100.0, 0, 99);
                if (totals.VerifiedFiles == 0 && totals.CopiedFiles > 0)
                {
                    ProgressPercent = Math.Clamp((double)totals.CopiedFiles / totals.DiscoveredFiles * 70.0, 0, 70);
                }
            }
            ProgressCountsText = $"{totals.CopiedFiles:N0} / {totals.DiscoveredFiles:N0} files";

            var statusKind = result.Manifest.Status == BackupJobStatus.CompletedVerified ? "Success" : "Warning";
            AddLog(FinalStatusHeading, statusKind);

            // Register newly created backup directly into local history catalog
            await _services.DiscoveryService.RescanAndMergeHistoryAsync(
                _services.Settings.DefaultScanRoots.Concat([DestinationPath]),
                includeRemovableDrives: false);

            _main.SetStatus(
                FinalStatusHeading,
                isBusy: false,
                isError: result.Manifest.Status is BackupJobStatus.Failed or BackupJobStatus.DestinationDisconnected,
                isWarning: result.Manifest.Status is BackupJobStatus.Cancelled or BackupJobStatus.CompletedWithErrors or BackupJobStatus.CompletedUnverified);
        }
        catch (OperationCanceledException)
        {
            FatalError = "Backup was cancelled before finishing. Original files remain untouched.";
            AddLog(FatalError, "Warning");
            _main.SetStatus("Backup cancelled", isWarning: true);
        }
        catch (Exception ex)
        {
            FatalError = ex.Message;
            AddLog($"Error: {ex.Message}", "Error");
            _main.SetStatus("Backup failed", isError: true);
        }
        finally
        {
            _stopwatch?.Stop();
            var elapsedSeconds = Math.Max(0.001, _stopwatch?.Elapsed.TotalSeconds ?? 0.001);
            if (FinalResult is { } doneResult)
            {
                var verifiedBytes = doneResult.Manifest.Files
                    .Where(f => f.Status is FileEntryStatus.Copied or FileEntryStatus.Verified)
                    .Sum(f => f.SizeBytes);
                if (verifiedBytes > 0)
                {
                    SpeedText = $"{AppServices.FormatBytes((long)(verifiedBytes / elapsedSeconds))}/s";
                }
                else
                {
                    SpeedText = "—";
                }

                EtaText = doneResult.Manifest.Status == BackupJobStatus.CompletedVerified ? "Done" : "Stopped";
            }
            else
            {
                SpeedText = "—";
                EtaText = "Stopped";
            }

            _backupCts?.Dispose();
            _backupCts = null;
            IsRunning = false;
            IsCompleted = true;
            PhaseLabel = FinalStatusHeading;
        }
    }

    private void OnBackupProgress(BackupProgressReport report)
    {
        Mvvm.DispatchHelper.InvokeOnUiThread(() =>
        {
            if (report.Phase != _lastLoggedPhase)
            {
                _lastLoggedPhase = report.Phase;
                var phaseMsg = report.Phase switch
                {
                    BackupPhase.Validating => "Validating destination and safety checks...",
                    BackupPhase.Scanning => "Scanning source folders...",
                    BackupPhase.Copying => "Copying files and computing SHA-256 hashes...",
                    BackupPhase.Verifying => "Independently verifying copied files...",
                    BackupPhase.Finalizing => "Saving final manifest...",
                    BackupPhase.Completed => "Finishing backup session...",
                    _ => report.Phase.ToString()
                };
                PhaseLabel = phaseMsg;
                AddLog(phaseMsg, "Info");
            }

            if (report.Phase is BackupPhase.Copying or BackupPhase.Verifying)
            {
                FailedCount = report.FailedFiles;
                CurrentFile = report.CurrentFile ?? string.Empty;
                ProgressCountsText = $"{report.ProcessedFiles:N0} / {report.TotalFiles:N0} files";
                ProgressBytesText = $"{AppServices.FormatBytes(report.ProcessedBytes)} / {AppServices.FormatBytes(report.TotalBytes)}";

                // Progress weighted: 0-70% copying, 70-99% verifying
                if (report.TotalFiles > 0)
                {
                    if (report.Phase == BackupPhase.Copying)
                    {
                        ProgressPercent = report.TotalBytes > 0
                            ? Math.Clamp((double)report.ProcessedBytes / report.TotalBytes * 70.0, 0, 70)
                            : Math.Clamp((double)report.ProcessedFiles / report.TotalFiles * 70.0, 0, 70);
                    }
                    else
                    {
                        ProgressPercent = Math.Clamp(70.0 + ((double)report.ProcessedFiles / report.TotalFiles * 29.0), 70, 99);
                    }
                }
            }

            if (_stopwatch is { Elapsed.TotalSeconds: >= 0.5 } && report.ProcessedBytes > 0)
            {
                var bytesPerSecond = report.ProcessedBytes / _stopwatch.Elapsed.TotalSeconds;
                SpeedText = $"{AppServices.FormatBytes((long)bytesPerSecond)}/s";
                var remainingBytes = Math.Max(0, report.TotalBytes - report.ProcessedBytes);
                EtaText = bytesPerSecond > 0 && report.Phase == BackupPhase.Copying
                    ? AppServices.FormatDuration(TimeSpan.FromSeconds(remainingBytes / bytesPerSecond))
                    : "Verifying...";
            }
        });
    }

    private void CancelBackup()
    {
        if (_backupCts is not null && !_backupCts.IsCancellationRequested)
        {
            AddLog("Cancellation requested — stopping safely after current read/write...", "Warning");
            _backupCts.Cancel();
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
        PreviewWarnings.Clear();
        ReviewErrorMessage = null;
        FatalError = null;
        FinalResult = null;
        IsCompleted = false;
        CustomFolderName = string.Empty;
        LogEntries.Clear();
        LoadDiscoveredFolders();
        _main.SetStatus("Ready to protect your files");
    }

    private void AddLog(string message, string kind)
    {
        void Append()
        {
            LogEntries.Add(new ActivityLogEntry { Message = message, Kind = kind });
            if (LogEntries.Count > 200)
            {
                LogEntries.RemoveAt(0);
            }
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(Append);
        }
        else
        {
            Append();
        }
    }
}
