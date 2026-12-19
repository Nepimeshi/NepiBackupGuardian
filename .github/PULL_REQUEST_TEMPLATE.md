## Summary

<!-- Briefly explain what this pull request changes and why. -->

## Changes

- 

## Testing Performed

- [ ] `dotnet build NepiBackupGuardian.sln -c Release` succeeded with zero errors
- [ ] `dotnet test NepiBackupGuardian.sln -c Release` passed (unit + integration tests)
- [ ] Added or updated automated tests for changed behavior
- [ ] Verified UI changes manually (include sanitized screenshots below if applicable)

## Screenshots (if applicable)

<!-- Remove personal paths, usernames, and private filenames before uploading. -->

## Data-Integrity and Safety Impact

- [ ] Original source files are never deleted, moved, or modified
- [ ] Existing destination files are never silently overwritten
- [ ] Untrusted manifests and restore paths remain validated against traversal and Windows edge cases
- [ ] Reparse points / symlinks remain handled safely
- [ ] Incomplete, cancelled, or errored operations cannot report `CompletedVerified`
- [ ] No file contents, secrets, or unnecessary personal data are logged

## Checklist

- [ ] No build outputs (`bin/`, `obj/`, `publish/`), binaries, logs, or backup files committed
- [ ] Documentation updated where behavior changed
- [ ] Minimal dependencies preserved
