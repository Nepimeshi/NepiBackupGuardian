# Support

## Documentation

Before filing an issue, check the project documentation:

- [README](README.md) — Installation, usage guide, architecture, supported filesystems, and known limitations.
- [CHANGELOG](CHANGELOG.md) — Current release candidate history and verified changes.
- [Release Process](docs/RELEASE_PROCESS.md) — Building, publishing, and verifying releases.
- [Security Policy](SECURITY.md) — Reporting security vulnerabilities privately.

## Reporting Bugs and Asking Questions

Once this repository is published on GitHub, use the provided issue templates under **Issues**:

- **Bug Report** for crashes, failed backups/restores, UI layout issues, or inaccurate status reports.
- **Feature Request** for enhancement proposals (please avoid duplicating planned non-goals like cloud sync or automatic formatting).

## Collecting Diagnostic Information Safely

When reporting a problem, please provide:

- Application version (shown in the bottom-left sidebar).
- Windows version and display scaling (e.g., Windows 11 x64, 150% DPI).
- Source and destination filesystem formats (e.g., NTFS, FAT32, exFAT) and drive types (internal, USB flash drive, external HDD/SSD).
- Exact error message shown by the application.
- Whether the issue happened during scan/preview, copy, verification, restore, or history rescan.

**Privacy reminder:** Never upload personal files, real customer backups, unredacted `manifest.json` files containing private paths/filenames, or full `backup-catalog.json` files to public issues. Replace personal usernames and folder names with placeholders such as `C:\Users\Example\`.
