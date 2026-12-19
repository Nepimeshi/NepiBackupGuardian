# Security Policy

## Supported Versions

| Version | Status | Security Fixes |
| --- | --- | --- |
| `1.0.0-rc.2` | Release Candidate (pre-release) | Active |
| `< 1.0.0-rc.2` | Superseded development builds | None |

Nepi Backup Guardian is currently in pre-release status (`v1.0.0-rc.2`). Do not treat it as a hardened stable release until formal verification is complete.

## Reporting a Vulnerability

**Please do not report security vulnerabilities in public GitHub issues.**

Until a dedicated security contact address or GitHub repository URL is published by the maintainer, use **GitHub Private Vulnerability Reporting** (Security tab → *Report a vulnerability*) once the repository is hosted on GitHub, or contact the maintainer directly through an established private channel.

When reporting an issue, please include:

- A clear description of the vulnerability and potential impact.
- Exact steps to reproduce (using disposable test files only).
- Affected version and Windows OS build.
- Any relevant sanitized manifest excerpt (never attach real personal files, backups, or secrets).

## Security-Sensitive Areas

Reports involving the following areas are prioritized:

- **Restore path validation** (`PathGuard`, `ManifestValidator`) — path traversal, UNC/rooted paths, alternate data streams, reserved Windows device names, Unicode format/bidi characters, and root-prefix escapes.
- **Reparse point / symlink / junction handling** — escaping selected source/backup/restore roots or TOCTOU race conditions.
- **Manifest deserialization & untrusted input** — malformed JSON, schema-version handling, duplicate entries, invalid hashes, or oversized allocations.
- **Overwrite and recursion guards** — any path that allows silent overwrite of existing files or recursive backup loops.
- **Integrity verification** — any scenario where corrupted, incomplete, cancelled, or modified files are falsely reported as verified.

## Known Security Limitations

- **TOCTOU window**: Filesystem checks (`HasReparsePointInChain`) and subsequent file open/move operations are not yet performed via handle-relative Win32 APIs (`NtCreateFile` / `FILE_FLAG_OPEN_REPARSE_POINT`).
- **Unsigned binaries**: Release executables are currently unsigned until a code-signing certificate is configured.
- **No encryption at rest**: Backups store files in their original readable format on the destination drive. Users requiring confidentiality should store backups on encrypted drives (e.g., BitLocker).

## Responsible Disclosure

Please allow reasonable time for investigation and remediation before publicly disclosing a vulnerability. Avoid testing against computers or data you do not own or have explicit permission to inspect.
