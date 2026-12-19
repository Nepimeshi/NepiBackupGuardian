<#
.SYNOPSIS
    Builds, tests, publishes, and checksums Nepi Backup Guardian for Windows x64.

.DESCRIPTION
    Runs a full Release build and all automated tests, then publishes both the
    self-contained single-file executable and the portable folder distribution
    into a fresh output directory (refusing to overwrite unrelated folders).
    Generates a SHA256SUMS.txt file for release verification.

.PARAMETER OutputRoot
    Output directory for release artifacts. Defaults to ".\publish\release".

.PARAMETER Runtime
    Target Runtime Identifier. Defaults to "win-x64".

.PARAMETER SkipTests
    Skips running automated tests (not recommended for release builds).
#>
[CmdletBinding()]
param(
    [string]$OutputRoot = (Join-Path (Get-Location) "publish\release"),
    [string]$Runtime = "win-x64",
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$solutionPath = Join-Path $repoRoot "NepiBackupGuardian.sln"
$appProject = Join-Path $repoRoot "src\NepiBackupGuardian.App\NepiBackupGuardian.App.csproj"

if (-not (Test-Path $solutionPath)) {
    throw "Solution file not found at '$solutionPath'."
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET SDK ('dotnet') is required and was not found on PATH."
}

$resolvedOut = [System.IO.Path]::GetFullPath($OutputRoot)
$portableDir = Join-Path $resolvedOut "$Runtime-portable"
$singleFileDir = Join-Path $resolvedOut "$Runtime-singlefile"
$checksumsPath = Join-Path $resolvedOut "SHA256SUMS.txt"

# Safety guard: refuse to write directly into a drive root or non-empty unrelated folder.
$driveRoot = [System.IO.Path]::GetPathRoot($resolvedOut)
if ([string]::Equals($resolvedOut.TrimEnd('\'), $driveRoot.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to use drive root '$resolvedOut' as output directory."
}

if ((Test-Path $portableDir) -and (Get-ChildItem $portableDir -Force | Measure-Object).Count -gt 0) {
    throw "Portable output directory '$portableDir' already exists and is not empty. Choose a new -OutputRoot or remove the old release folder manually."
}

if ((Test-Path $singleFileDir) -and (Get-ChildItem $singleFileDir -Force | Measure-Object).Count -gt 0) {
    throw "Single-file output directory '$singleFileDir' already exists and is not empty. Choose a new -OutputRoot or remove the old release folder manually."
}

Push-Location $repoRoot
try {
    Write-Host "==> Restoring solution..." -ForegroundColor Cyan
    dotnet restore $solutionPath
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE)." }

    Write-Host "==> Building Release configuration..." -ForegroundColor Cyan
    dotnet build $solutionPath -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)." }

    if (-not $SkipTests) {
        Write-Host "==> Running all automated tests (Release)..." -ForegroundColor Cyan
        dotnet test $solutionPath -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "Automated tests failed ($LASTEXITCODE)." }
    } else {
        Write-Warning "Skipping automated tests (-SkipTests was specified)."
    }

    New-Item -ItemType Directory -Force -Path $portableDir | Out-Null
    New-Item -ItemType Directory -Force -Path $singleFileDir | Out-Null

    Write-Host "==> Publishing self-contained portable folder ($Runtime)..." -ForegroundColor Cyan
    dotnet publish $appProject -c Release -r $Runtime --self-contained true -o $portableDir
    if ($LASTEXITCODE -ne 0) { throw "Portable publish failed ($LASTEXITCODE)." }

    Write-Host "==> Publishing self-contained single-file executable ($Runtime)..." -ForegroundColor Cyan
    dotnet publish $appProject -c Release -r $Runtime --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -o $singleFileDir
    if ($LASTEXITCODE -ne 0) { throw "Single-file publish failed ($LASTEXITCODE)." }

    # Remove optional .pdb files from the single-file distribution directory only
    Get-ChildItem -Path $singleFileDir -Filter "*.pdb" -File | Remove-Item -Force

    Write-Host "==> Generating SHA-256 checksums..." -ForegroundColor Cyan
    $exePath = Join-Path $singleFileDir "NepiBackupGuardian.App.exe"
    $hash = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $Runtime-singlefile/NepiBackupGuardian.App.exe" | Set-Content -Path $checksumsPath -Encoding ascii

    Write-Host ""
    Write-Host "Release artifacts created successfully:" -ForegroundColor Green
    Write-Host "  Single-file: $exePath"
    Write-Host "  Portable:    $portableDir"
    Write-Host "  Checksums:   $checksumsPath"
    Write-Host "  SHA-256:     $hash"
}
finally {
    Pop-Location
}
