# Release Process

This document describes the repeatable release process for **Nepi Backup Guardian**.

Do **not** promote a release candidate to a stable public release until every required automated and manual verification step below is complete.

## Versioning

- Pre-releases use semantic versioning with a release candidate suffix, e.g. `1.0.0-rc.2` (proposed Git tag: `v1.0.0-rc.2`).
- Stable releases remove the suffix, e.g. `1.0.0` (Git tag: `v1.0.0`).
- Keep `<Version>`, `<AssemblyVersion>`, and `<FileVersion>` in `src/NepiBackupGuardian.App/NepiBackupGuardian.App.csproj` synchronized with the release tag.

## Step 1 — Run Release Tests and Build

From the repository root:

```powershell
dotnet restore NepiBackupGuardian.sln
dotnet build NepiBackupGuardian.sln -c Release --no-restore
dotnet test NepiBackupGuardian.sln -c Release --no-build
```

All unit and integration tests must pass with zero errors.

## Step 2 — Publish Both Self-Contained Distributions

Use the provided release script (it restores, builds, tests, publishes both formats into a fresh output directory, removes optional `.pdb` files from the single-file folder, and generates `SHA256SUMS.txt`):

```powershell
.\scripts\build-release.ps1 -OutputRoot ".\publish\v1.0.0-rc.2"
```

The script refuses to overwrite non-empty output folders or target a drive root, and stops immediately if any build or test step fails.

Outputs produced:
- `<OutputRoot>\win-x64-singlefile\NepiBackupGuardian.App.exe`
- `<OutputRoot>\win-x64-portable\` (403-file folder fallback)
- `<OutputRoot>\SHA256SUMS.txt`

## Step 3 — Verify Published Artifacts

1. Copy only `NepiBackupGuardian.App.exe` into an isolated folder and launch it with no `.NET` environment variables on `PATH`.
2. Confirm PE version metadata and icon in File Properties.
3. Verify checksum:
   ```powershell
   Get-FileHash ".\publish\v1.0.0-rc.2\win-x64-singlefile\NepiBackupGuardian.App.exe" -Algorithm SHA256
   ```
4. Complete the manual pre-release checklist on real hardware / clean VM:
   - [ ] Fresh Windows 10/11 VM with **no .NET runtime** installed.
   - [ ] Backup and SHA-256 verified restore on an external **NTFS** HDD/SSD.
   - [ ] Backup and SHA-256 verified restore on an **exFAT** drive.
   - [ ] Physical **USB hot-unplug** during active backup, reconnect, and verify accurate incomplete/disconnected status.
   - [ ] Real **drive-letter reassignment** test verifying history re-linking.
   - [ ] Code signing check (if a certificate is configured).

## Step 4 — Prepare Release Notes

Summarize verified features, fixed bugs, checksums (`SHA256SUMS.txt`), and **every remaining limitation** or untested hardware scenario. Never claim a release candidate is fully verified if manual hardware/VM checks are still open.

## Step 5 — Tag and Publish a Pre-Release (Manual Approval Required)

After human review and approval:

```powershell
git tag -a v1.0.0-rc.2 -m "Nepi Backup Guardian 1.0.0 RC2"
git push origin v1.0.0-rc.2
```

Upload `NepiBackupGuardian.App.exe`, a zipped copy of `win-x64-portable/`, and `SHA256SUMS.txt` as **GitHub Release assets** marked as a **pre-release**. Never commit release binaries into the Git source tree.

## Step 6 — Promoting RC to Stable

Promote to a stable release (`v1.0.0`, non-pre-release) only after:
- All manual hardware and clean Windows VM tests pass with zero critical or data-integrity defects.
- `LICENSE` file is reviewed and kept accurate.
- Security review findings in `SECURITY.md` are acknowledged or resolved.
