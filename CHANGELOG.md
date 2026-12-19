# Changelog

All notable changes to **Nepi Backup Guardian** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0-rc.2] — Unreleased Pre-Release

### Added
- **FAT32 individual file-size hard enforcement**:
  - Enforces the `4,294,967,295`-byte (`UInt32.MaxValue`) FAT32 limit inside `SpaceGuard` and `BackupEngine.ExecuteBackupAsync` (throwing `Fat32FileSizeLimitException` with affected filenames and byte sizes).
  - Review step displays oversized FAT32 files with checkboxes so users can deselect them without modifying originals (deselected entries are recorded as `UserExcluded`).
  - Boundary tests covering exact `UInt32.MaxValue` and `UInt32.MaxValue + 1` bytes.
- **Removable-drive volume identity recognition**:
  - Added `IVolumeIdentityProvider`, `VolumeIdentity`, `VolumeMatchResult`, and `VolumeIdentityMatcher` in Core.
  - Added read-only `WindowsVolumeIdentityProvider` using Win32 `GetVolumeNameForVolumeMountPointW` and `GetVolumeInformationW` to read volume GUID paths and volume serial numbers.
  - `BackupSessionDiscoveryService` stores optional volume identity fields in the local history catalog (`manifest.json` v1.0 schema unchanged) and safely re-links a single unavailable session when a removable drive receives a new drive letter, while preserving copied backups on different volumes and ambiguous matches as duplicates.
- **GitHub repository preparation**:
  - Added `README.md`, `CONTRIBUTING.md`, `SECURITY.md`, `SUPPORT.md`, `CODE_OF_CONDUCT.md`, `docs/RELEASE_PROCESS.md`, issue/PR templates, `.gitignore`, `.gitattributes`, `.editorconfig`, Dependabot config, CI workflow, release build script, and sanitized documentation screenshots.

### Fixed
- Cancelled backup and restore operations now preserve their actual partial/zero progress percentages and counts instead of jumping to `100%` during finalization.
- Bottom status indicator displays an amber warning dot for `Cancelled`, `Partial`, `CompletedWithErrors`, and `CompletedUnverified` outcomes.

## [1.0.0-rc.1] — Initial Release Candidate

### Added
- **Core architecture & safety guards**:
  - Solution separated into `Core`, `Infrastructure`, `App` (WPF MVVM), `Core.Tests`, and `Integration.Tests` targeting `.NET 10 LTS`.
  - `PathGuard` (traversal, rooted/UNC, drive-relative, ADS, reserved Windows device names before the first dot, trailing dots/spaces, control/Unicode format chars, root-prefix escapes).
  - `RecursionGuard`, `SourceOverlapGuard`, `SourceModificationGuard`, `SpaceGuard`, and `ManifestValidator`.
- **Backup engine**:
  - Personal folder discovery (`Desktop`, `Documents`, `Downloads`, `Pictures`, `Videos`, `Music`) plus custom folder selection.
  - Iterative recursive scan with progress reporting and preview totals (files, bytes, skipped entries, inaccessible entries).
  - Bounded-memory asynchronous streaming copy with simultaneous SHA-256 hashing, source modification detection, `.part` temporary files, atomic finalization, and independent destination SHA-256 re-read verification.
  - Incremental JSON manifest persistence (`schemaVersion: "1.0"`), optional machine metadata (disabled by default), cancellation, and external-drive disconnection detection.
- **Restore engine & history**:
  - Full backup, source-root, folder-prefix, or individual-file selection with preview.
  - Pre-restore SHA-256 verification, bounded-memory streaming to `.part`, independent `.part` SHA-256 verification prior to atomic promotion.
  - Conflict policies: `Skip`, `RenameWithSuffix`, and explicitly confirmed `Overwrite`.
  - Reparse-point checks across source and destination chains.
  - Backup discovery across configured folders and removable drives, malformed/unsupported schema classification, duplicate ID detection, and searchable local catalog.
- **WPF desktop UI & motion system**:
  - Home dashboard, 4-step Backup Wizard, live Backup Progress, 4-step Restore Wizard, Backup History, and Settings.
  - Per-monitor v2 DPI awareness, `asInvoker` manifest (no unnecessary elevation), light native Windows title bar, rounded `ComboBox` styling, and multi-resolution brand `.ico`.
  - Lightweight `Storyboard` transitions, `CircularProgressRing`, gradient `ProgressBar`, `ActivitySpinner`, and Windows reduced-motion (`SystemParameters.ClientAreaAnimation`) support.
- **Release packaging**:
  - Self-contained `win-x64` single-file and portable-folder publishing options.
  - Reliability tests covering a 64 MB file, a 500-file / 25-folder tree, and a > 260-character path.
