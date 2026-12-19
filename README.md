<p align="center">
  <img src="docs/images/banner.png" alt="Nepi Backup Guardian" width="100%" />
</p>

<p align="center">
  <img src="docs/images/logo.png" alt="Nepi Backup Guardian Logo" width="84" />
</p>

<h1 align="center">Nepi Backup Guardian</h1>

<p align="center">
  A clean, safety-first Windows desktop backup and restoration utility built with C#, WPF, and .NET 10 LTS.<br />
  Designed for people preparing to reinstall Windows and technicians backing up customer computers.
</p>

<p align="center">
  <strong>Status:</strong> Version 1.0.0 Release Candidate 2 (RC2) &nbsp;·&nbsp;
  <strong>Platform:</strong> Windows 10/11 (x64) &nbsp;·&nbsp;
  <strong>License:</strong> <a href="LICENSE">MIT</a>
</p>

---

## About

Preparing to reinstall Windows or moving a customer's files should never be stressful or risky. **Nepi Backup Guardian** creates non-destructive, SHA-256 verified backups of your personal and custom folders onto external drives or secondary folders, then lets you restore all or selected files with strict path validation and explicit conflict protection.

Everything runs locally with **zero cloud accounts**, **zero telemetry**, **zero unnecessary elevation**, and **zero third-party runtime dependencies** in production.

---

## Screenshots

> Captured directly from the running WPF application using neutral disposable sample folders.

| Home Dashboard | Choose Folders (Backup Step 1) |
| --- | --- |
| ![Home Dashboard](docs/images/home.png) | ![Choose Folders](docs/images/backup-select.png) |

| Review Backup Plan (Backup Step 3) | Live Backup Progress (Backup Step 4) |
| --- | --- |
| ![Review Backup Plan](docs/images/backup-review.png) | ![Live Backup Progress](docs/images/backup-progress.png) |

| Backup Completed & Verified | Restore Destination & Safety Options |
| --- | --- |
| ![Backup Completed](docs/images/backup-complete.png) | ![Restore Workflow](docs/images/restore-workflow.png) |

| Backup History & Validation Details | Settings |
| --- | --- |
| ![Backup History](docs/images/history.png) | ![Settings](docs/images/settings.png) |

---

## Features

All features listed below are verified in the codebase:

- **Personal folder discovery** — Automatically locates `Desktop`, `Documents`, `Downloads`, `Pictures`, `Videos`, and `Music`.
- **Custom folder selection** — Add any additional folders to back up, with automatic overlapping/nested source detection and deduplication.
- **Pre-flight backup preview** — Scans recursively to report file count, total storage required, skipped entries, inaccessible items, and free-space safety checks.
- **Destination validation** — Blocks recursive backups inside selected sources, verifies writability, and checks available free space against a configurable safety margin.
- **FAT32 file-size enforcement** — Hard-blocks individual files exceeding `4,294,967,295` bytes (`UInt32.MaxValue`) on FAT32 inside both the Review step and `BackupEngine`, listing affected files and allowing per-file deselection.
- **Bounded-memory streaming copy** — Copies large files asynchronously using configurable buffers (`64 KB` to `4 MB`) while computing source SHA-256 hashes on the fly.
- **Independent SHA-256 verification** — Re-reads every copied file from disk after copying and compares SHA-256 digests before marking entries `Verified`.
- **Incremental JSON manifests** — Persists backup progress atomically (`manifest.tmp.json` → `manifest.json`, schema v1.0) so interrupted runs never masquerade as complete.
- **Cancellation & disconnect handling** — Stops safely mid-stream on user cancellation or drive disconnection, recording accurate `Cancelled` or `DestinationDisconnected` states.
- **Safe, selective restoration** — Restore an entire backup, source roots, specific folders, or individual files with pre-restore SHA-256 verification, `.part` temporary staging, and independent verification before atomic promotion.
- **Restore conflict protection** — Supports `Skip`, `RenameWithSuffix` (keep both), and explicitly confirmed `Overwrite`.
- **Removable-drive discovery & volume identity** — Scans ready removable drives, reads Win32 volume GUID paths and serial numbers, safely re-links a single unavailable history entry when a drive letter changes, and preserves copied or ambiguous sessions as duplicates.
- **Searchable backup history** — Filter by text, status, availability, and date; flags malformed manifests, unsupported schemas, and duplicate Backup IDs.
- **Optional machine metadata** — Machine name and username are omitted from backup manifests by default for privacy.
- **Animated progress & reduced-motion support** — Lightweight WPF `Storyboard` transitions, circular progress ring, gradient progress bar, and activity spinner synchronized to real engine events while respecting Windows reduced-motion preferences (`SystemParameters.ClientAreaAnimation`).

---

## Safety and Integrity

- **Read-only source handling** — Original source files are opened read-only and are never deleted, moved, or modified.
- **No silent overwrites** — New backups always write to a unique folder (refusing existing folders). Restores default to `Skip` and refuse `Overwrite` unless explicitly confirmed.
- **Independent verification** — Backups re-read every copied destination file to verify SHA-256. Restores pre-verify backup files before writing and independently verify the restored `.part` file before atomic promotion.
- **Source modification detection** — Compares file size and last-write UTC timestamp before and after copying; modified files are flagged `SourceChangedDuringBackup` and prevent `CompletedVerified`.
- **Untrusted manifest & path validation** — `ManifestValidator` and `PathGuard` reject `..` traversal, rooted/absolute paths, UNC paths, drive-relative paths, NTFS alternate data streams (`:`), reserved Windows device names (including prefixes before the first dot such as `CON.tar.gz`), trailing dots/spaces, control/Unicode format characters, and root-prefix escapes.
- **Reparse point handling** — Inspects `FileAttributes.ReparsePoint` on source files/directories and along restore source/target path chains, skipping or rejecting symlinks and junctions. *(Note: standard user-mode path checks cannot completely eliminate local TOCTOU race conditions against a privileged/malicious local process.)*
- **Truthful status reporting** — Incomplete, cancelled, errored, modified, disconnected, or unverified operations are never reported as `CompletedVerified`, and UI progress bars never jump to `100%` on cancelled runs.
- **Least privilege** — Runs as a standard user (`asInvoker`); inaccessible protected files are logged and isolated without crashing the job.
- **No file-content logging** — Application logs record phases, status outcomes, paths, and error messages only.

---

## Installation

When distributed via GitHub Releases (not committed to the source repository), two self-contained Windows x64 formats are produced:

1. **Single-file executable (recommended)** — `NepiBackupGuardian.App.exe` (~62 MB compressed). Copy to any folder or USB drive and double-click to launch.
2. **Portable folder** — `win-x64-portable/` (~140 MB, 403 files). Useful if an endpoint antivirus flags self-extracting single-file executables.

Neither self-contained build requires a separately installed .NET runtime on Windows 10/11 (x64).

> **Note:** Release Candidate binaries are currently **unsigned**. Windows SmartScreen may display an "Unknown publisher" warning on first launch until code signing is configured. Always verify downloaded binaries against the published `SHA256SUMS.txt`.

---

## Usage Guide

1. **Create a backup**
   - Open **New Backup** → select personal folders (`Desktop`, `Documents`, etc.) and/or click **+ Add Custom Folder...**.
   - Choose an external drive or separate folder on **Destination** (recursive destinations inside sources are blocked automatically).
   - Review file count, total size, skipped/inaccessible entries, and any **oversized FAT32 files** on **Review**. If a file exceeds FAT32's limit, uncheck it to exclude it or choose an NTFS/exFAT drive.
   - Click **Start Backup & Verify**. Do not unplug the drive until verification completes.
2. **Find previous backups**
   - Open **Backup History** and click **Rescan Drives** (scans ready removable drives and configured scan folders) or **Add Folder & Scan**.
   - Use the search box and status filter to inspect past sessions, validation notes, and duplicate ID warnings.
3. **Restore files**
   - Open **Restore** (or click **Restore from this backup** in History).
   - Select a valid backup session, then choose **Restore everything**, **Choose folders**, or **Choose files**.
   - Select a destination folder, structure mode, and conflict policy (`Skip`, `Keep both`, or explicitly confirmed `Overwrite`).
   - Click **Check Preview** and then **Start Restore & Verify**.

---

## Supported Filesystems

| Filesystem | Implementation Support | Physical Hardware Testing Status |
| --- | --- | --- |
| **NTFS** | Full support (no 4 GiB single-file limit). | Verified on internal NTFS volumes (`C:\`, `O:\`); external NTFS HDD/SSD pending manual test. |
| **FAT32** | Supported with hard preflight enforcement of `4,294,967,295`-byte (`UInt32.MaxValue`) max individual file size and per-file deselection. | Verified via real backup, discovery, and SHA-256 restore on a physical removable FAT32 USB flash drive; >4 GiB boundary verified via automated tests. |
| **exFAT** | Treated as non-FAT32 (no 4 GiB file limit). | Pending physical exFAT hardware test. |

---

## Architecture

```mermaid
flowchart TD
    UI["NepiBackupGuardian.App\n(WPF MVVM, Design System, Motion)"] --> Core["NepiBackupGuardian.Core\n(Domain Models, Manifest, Guards, Engines)"]
    Core --> Infra["NepiBackupGuardian.Infrastructure\n(Windows I/O, SHA-256, Volume Identity, JSON Stores)"]
    CoreTests["NepiBackupGuardian.Core.Tests\n(xUnit Unit Tests)"] --> Core
    IntTests["NepiBackupGuardian.Integration.Tests\n(xUnit Filesystem Integration Tests)"] --> Core
    IntTests --> Infra
```

### Solution Structure

```text
├── NepiBackupGuardian.sln
├── src/
│   ├── NepiBackupGuardian.Core/            # Pure domain logic, safety guards, engines, interfaces (no WPF)
│   ├── NepiBackupGuardian.Infrastructure/  # Windows filesystem, SHA-256 streaming, Win32 volume identity, JSON stores
│   └── NepiBackupGuardian.App/             # WPF desktop app (net10.0-windows), MVVM views & motion system
├── tests/
│   ├── NepiBackupGuardian.Core.Tests/      # Unit tests for guards, manifest validation, FAT32 & volume matching
│   └── NepiBackupGuardian.Integration.Tests/ # Real temp-dir backup, restore, failure, large-file & long-path tests
├── docs/
│   ├── images/                             # Logo, banner, and sanitized application screenshots
│   └── RELEASE_PROCESS.md                  # Repeatable release & verification checklist
├── scripts/
│   └── build-release.ps1                   # Builds, tests, publishes both formats & writes SHA256SUMS.txt
└── .github/                                # CI workflow, Dependabot, issue & PR templates
```

---

## Build From Source

### Prerequisites

- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Commands

```powershell
# Restore dependencies
dotnet restore NepiBackupGuardian.sln

# Build Debug or Release
dotnet build NepiBackupGuardian.sln -c Debug
dotnet build NepiBackupGuardian.sln -c Release

# Run all unit and integration tests (Release)
dotnet test NepiBackupGuardian.sln -c Release

# Launch the WPF application
dotnet run --project src/NepiBackupGuardian.App/NepiBackupGuardian.App.csproj
```

To create self-contained release builds and checksums:

```powershell
.\scripts\build-release.ps1 -OutputRoot ".\publish\v1.0.0-rc.2"
```

---

## Known Limitations

- **No Volume Shadow Copy Service (VSS)** — Open files held under exclusive locks (such as active Outlook `.pst` files or live browser databases) cannot be read and are reported as `Failed`.
- **No automatic resume** — Interrupted or cancelled runs persist accurate incomplete/cancelled manifests and must be started as a new session.
- **No portable history mode yet** — `settings.json`, `backup-catalog.json`, and restore reports are currently stored under `%LocalAppData%\NepiBackupGuardian\`.
- **Unsigned executable** — Not yet signed with a code-signing certificate.
- **No backup encryption at rest** — Files are copied in their original readable format; use BitLocker or drive encryption if confidentiality is required.
- **Pending manual hardware/VM verification**:
  - Clean Windows 10/11 VM with no .NET runtime installed (standalone launch was tested with stripped `PATH` and `DOTNET_ROOT` on a dev machine only).
  - External NTFS HDD/SSD and exFAT physical tests.
  - Physical USB hot-unplug during active backup, reconnect, and real OS drive-letter reassignment.
  - Physical multi-monitor DPI drag transition.
- **User-mode reparse point checks** — Standard filesystem checks have a theoretical local TOCTOU window compared to handle-relative Win32 APIs.

---

## Project Status

Current version: **`1.0.0-rc.2` (Release Candidate 2 — Pre-Release)**.

This project is **not** yet labeled a stable public release. See [docs/RELEASE_PROCESS.md](docs/RELEASE_PROCESS.md) for the criteria required before promoting to `1.0.0`.

---

## Contributing & Security

- Contributions: see [CONTRIBUTING.md](CONTRIBUTING.md) and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).
- Support & diagnostics: see [SUPPORT.md](SUPPORT.md).
- Security vulnerabilities: see [SECURITY.md](SECURITY.md).

---

## License

This project is licensed under the [MIT License](LICENSE). Copyright © 2026 Nepi.
