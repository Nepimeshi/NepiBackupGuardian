# Contributing to Nepi Backup Guardian

Thank you for your interest in contributing to **Nepi Backup Guardian**. Reliability and data safety come first in every change.

## Prerequisites

- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Git

No third-party dependencies are required for the production projects (`Core`, `Infrastructure`, and `App`).

## Build and Test

Run all commands from the repository root:

```powershell
# Restore packages
dotnet restore NepiBackupGuardian.sln

# Build Debug or Release
dotnet build NepiBackupGuardian.sln -c Debug
dotnet build NepiBackupGuardian.sln -c Release

# Run all unit and integration tests
dotnet test NepiBackupGuardian.sln -c Release

# Launch the WPF application
dotnet run --project src/NepiBackupGuardian.App/NepiBackupGuardian.App.csproj
```

## Code Organization

- `src/NepiBackupGuardian.Core` — Pure domain models, safety guards, manifest schema/validation, backup/restore/discovery orchestrators, and interfaces (no WPF dependency).
- `src/NepiBackupGuardian.Infrastructure` — Windows filesystem, SHA-256 streaming, storage inspection, volume identity P/Invoke, and atomic JSON stores.
- `src/NepiBackupGuardian.App` — WPF desktop application (`net10.0-windows`, MVVM), design system, lightweight motion helpers, and views.
- `tests/NepiBackupGuardian.Core.Tests` — Fast xUnit unit tests for safety guards, validation, and status rules.
- `tests/NepiBackupGuardian.Integration.Tests` — Real temporary-directory filesystem tests for backup, restore, failure isolation, FAT32 limits, volume identity, and discovery.

## Coding Conventions

- Follow `.editorconfig` (file-scoped namespaces, 4-space indentation, explicit accessibility modifiers, UTF-8).
- Keep UI, orchestration, and filesystem operations cleanly separated.
- Use `async`/`await` with `CancellationToken` for lengthy I/O.
- Keep dependencies minimal; justify any new NuGet package in your pull request.

## Data-Safety Requirements

Every pull request affecting backup, restore, discovery, or path handling **must** preserve these guarantees:

1. Never delete, move, or modify original source files.
2. Never silently overwrite existing destination files.
3. Never automatically format drives or require administrator privileges unnecessarily.
4. Treat backup manifests as untrusted input and validate all restore paths against traversal and Windows edge cases.
5. Inspect and handle symbolic links / reparse points safely.
6. Never report `CompletedVerified` for incomplete, cancelled, errored, or unverified operations.
7. Never log file contents, secrets, or unnecessary personal information.

## Pull Request Expectations

- Keep changes focused and small.
- Add or update xUnit tests for behavioral changes.
- Confirm `dotnet build NepiBackupGuardian.sln -c Release` succeeds with zero errors and all tests pass.
- Include sanitized screenshots (no personal usernames, paths, or private data) for UI changes.
- Never commit build outputs, published binaries, backups, manifests, or logs.

## License

By contributing to Nepi Backup Guardian, you agree that your contributions will be licensed under the [MIT License](LICENSE).
