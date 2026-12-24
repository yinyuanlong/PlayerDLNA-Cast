param(
    [string]$ProjectPath = (Join-Path $PSScriptRoot '..\src\PlayerDlna\PlayerDlna.csproj'),
    [string]$Version = '',
    [string]$Configuration = 'Release',
    [string]$RuntimeIdentifier = 'win-x64',
    [string]$OutputRoot = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$FfmpegPath = '',
    [string]$UxPlayPath = '',
    [string]$FfmpegLicensePath = '',
    [string]$UxPlayLicensePath = '',
    [switch]$AllowMissingSidecars,
    [switch]$AllowMissingThirdPartyLicenses,
    [switch]$SlimSidecars,
    [switch]$NoAirPlaySidecar,
    [switch]$KeepStaging
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Resolve-RepositoryRoot {
    return (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}

function Resolve-Executable {
    param(
        [string]$ExplicitPath,
        [string]$EnvironmentVariable,
        [string[]]$CandidatePaths,
        [string]$CommandName
    )

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $candidates += $ExplicitPath
    }

    $envValue = [Environment]::GetEnvironmentVariable($EnvironmentVariable)
    if (-not [string]::IsNullOrWhiteSpace($envValue)) {
        $candidates += $envValue
    }

    $candidates += $CandidatePaths

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }

        $fullPath = [System.IO.Path]::GetFullPath($candidate)
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            return $fullPath
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($CommandName)) {
        $command = Get-Command $CommandName -ErrorAction SilentlyContinue
        if ($null -ne $command -and -not [string]::IsNullOrWhiteSpace($command.Source)) {
            return $command.Source
        }
    }

    return $null
}

function Test-StaticFfmpegExecutable {
    param(
        [string]$Path
    )

    $directory = Split-Path -Parent $Path
    $runtimeDlls = Get-ChildItem -LiteralPath $directory -Filter '*.dll' -File -ErrorAction SilentlyContinue
    return @($runtimeDlls).Count -eq 0
}

function Resolve-FfmpegExecutable {
    param(
        [string]$ExplicitPath,
        [string]$EnvironmentVariable,
        [string[]]$CandidatePaths,
        [string]$CommandName
    )

    $explicitCandidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $explicitCandidates += $ExplicitPath
    }

    $envValue = [Environment]::GetEnvironmentVariable($EnvironmentVariable)
    if (-not [string]::IsNullOrWhiteSpace($envValue)) {
        $explicitCandidates += $envValue
    }

    foreach ($candidate in $explicitCandidates) {
        $fullPath = [System.IO.Path]::GetFullPath($candidate)
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            return $fullPath
        }
    }

    $autoCandidates = @()
    foreach ($candidate in $CandidatePaths) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }

        $fullPath = [System.IO.Path]::GetFullPath($candidate)
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            $autoCandidates += $fullPath
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($CommandName)) {
        $commands = Get-Command $CommandName -All -ErrorAction SilentlyContinue
        foreach ($command in $commands) {
            if ($null -ne $command -and -not [string]::IsNullOrWhiteSpace($command.Source)) {
                $autoCandidates += $command.Source
            }
        }
    }

    $autoCandidates = @($autoCandidates | Select-Object -Unique)
    if (@($autoCandidates).Count -gt 0) {
        return $autoCandidates[0]
    }

    return $null
}

function Resolve-File {
    param(
        [string]$ExplicitPath,
        [string[]]$CandidatePaths
    )

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $candidates += $ExplicitPath
    }
    $candidates += $CandidatePaths

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }

        $fullPath = [System.IO.Path]::GetFullPath($candidate)
        if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            return $fullPath
        }
    }

    return $null
}

function Remove-DirectoryIfPresent {
    param(
        [string]$Path,
        [string]$AllowedRoot
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $resolvedPath = (Resolve-Path -LiteralPath $Path).Path
    $resolvedRoot = (Resolve-Path -LiteralPath $AllowedRoot).Path
    if (-not $resolvedPath.StartsWith($resolvedRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove path outside expected root: $resolvedPath"
    }

    Remove-Item -LiteralPath $resolvedPath -Recurse -Force
}

function Copy-LicenseIfPresent {
    param(
        [string]$SourcePath,
        [string]$DestinationPath
    )

    if (Test-Path -LiteralPath $SourcePath -PathType Leaf) {
        Copy-Item -LiteralPath $SourcePath -Destination $DestinationPath -Force
    }
}

function Copy-DirectoryContents {
    param(
        [string]$SourceDirectory,
        [string]$DestinationDirectory
    )

    New-Item -ItemType Directory -Path $DestinationDirectory -Force | Out-Null
    $excludedNames = @('.gitkeep', 'README.md', 'compile_commands.json')
    $items = Get-ChildItem -LiteralPath $SourceDirectory -Force -ErrorAction SilentlyContinue
    foreach ($item in $items) {
        if ($excludedNames -contains $item.Name) {
            continue
        }

        Copy-Item -LiteralPath $item.FullName -Destination $DestinationDirectory -Recurse -Force
    }
}

$repoRoot = Resolve-RepositoryRoot
$projectFullPath = [System.IO.Path]::GetFullPath($ProjectPath)
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-Date -Format 'yyyy.MM.dd-HHmm'
}

if ($RuntimeIdentifier -ne 'win-x64') {
    throw "Portable green release currently supports only win-x64. Requested: $RuntimeIdentifier"
}

$outputRootFullPath = [System.IO.Path]::GetFullPath($OutputRoot)
New-Item -ItemType Directory -Path $outputRootFullPath -Force | Out-Null

$packageName = "PlayerDlna-$Version-$RuntimeIdentifier-portable"
$stagingRoot = Join-Path $outputRootFullPath 'staging'
$publishDir = Join-Path $stagingRoot $packageName
$zipPath = Join-Path $outputRootFullPath "$packageName.zip"

Remove-DirectoryIfPresent -Path $publishDir -AllowedRoot $outputRootFullPath
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

Write-Host "Publishing $RuntimeIdentifier self-contained package..."
dotnet publish $projectFullPath `
    -c $Configuration `
    -r $RuntimeIdentifier `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=false `
    -p:PublishTrimmed=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:VlcWindowsX86Enabled=false `
    -p:VlcWindowsArm64Enabled=false `
    -p:PlayerDlnaCopyLocalSidecars=false `
    -o $publishDir

$unexpectedVlcArchitectures = @(
    (Join-Path $publishDir 'libvlc\win-x86'),
    (Join-Path $publishDir 'libvlc\win-arm64')
) | Where-Object { Test-Path -LiteralPath $_ }
if (@($unexpectedVlcArchitectures).Count -gt 0) {
    throw "Unexpected VLC architecture directories were published: $($unexpectedVlcArchitectures -join ', ')"
}

$requiredVlcPath = Join-Path $publishDir 'libvlc\win-x64\libvlc.dll'
if (-not (Test-Path -LiteralPath $requiredVlcPath -PathType Leaf)) {
    throw "Missing required LibVLC runtime file: $requiredVlcPath"
}

$ffmpegCandidatePaths = if ($SlimSidecars) {
    @(
        (Join-Path $repoRoot 'third_party\ffmpeg-static\ffmpeg.exe'),
        (Join-Path $repoRoot 'third_party\ffmpeg\ffmpeg.exe'),
        (Join-Path $repoRoot 'tools\ffmpeg-static\ffmpeg.exe'),
        (Join-Path $repoRoot 'tools\ffmpeg\ffmpeg.exe')
    )
}
else {
    @(
        (Join-Path $repoRoot 'third_party\ffmpeg\ffmpeg.exe'),
        (Join-Path $repoRoot 'third_party\ffmpeg-static\ffmpeg.exe'),
        (Join-Path $repoRoot 'tools\ffmpeg\ffmpeg.exe'),
        (Join-Path $repoRoot 'tools\ffmpeg-static\ffmpeg.exe')
    )
}

$ffmpeg = Resolve-FfmpegExecutable `
    -ExplicitPath $FfmpegPath `
    -EnvironmentVariable 'PLAYERDLNA_FFMPEG_PATH' `
    -CandidatePaths $ffmpegCandidatePaths `
    -CommandName 'ffmpeg'

$uxplay = if ($NoAirPlaySidecar) {
    $null
}
else {
    Resolve-Executable `
        -ExplicitPath $UxPlayPath `
        -EnvironmentVariable 'PLAYERDLNA_UXPLAY_PATH' `
        -CandidatePaths @(
            (Join-Path $repoRoot 'third_party\uxplay\uxplay-windows.exe'),
            (Join-Path $repoRoot 'tools\uxplay\uxplay-windows.exe')
        ) `
        -CommandName ''
}

if ($null -eq $ffmpeg -and -not $AllowMissingSidecars) {
    throw "Missing ffmpeg.exe. Pass -FfmpegPath, set PLAYERDLNA_FFMPEG_PATH, or place it under third_party\ffmpeg-static or third_party\ffmpeg."
}

if ($null -eq $uxplay -and -not $AllowMissingSidecars -and -not $NoAirPlaySidecar) {
    throw "Missing uxplay-windows.exe. Pass -UxPlayPath, set PLAYERDLNA_UXPLAY_PATH, or place it under third_party\uxplay."
}

if ($null -ne $ffmpeg) {
    $ffmpegTargetDir = Join-Path $publishDir 'tools\ffmpeg'
    New-Item -ItemType Directory -Path $ffmpegTargetDir -Force | Out-Null
    $ffmpegSourceDir = Split-Path -Parent $ffmpeg
    Copy-Item -LiteralPath $ffmpeg -Destination (Join-Path $ffmpegTargetDir 'ffmpeg.exe') -Force

    $ffmpegRuntimeDlls = if ($SlimSidecars) {
        @()
    }
    else {
        @(Get-ChildItem -LiteralPath $ffmpegSourceDir -Filter '*.dll' -File -ErrorAction SilentlyContinue)
    }

    foreach ($dll in $ffmpegRuntimeDlls) {
        Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $ffmpegTargetDir $dll.Name) -Force
    }

    Write-Host "Bundled FFmpeg: $ffmpeg"
    $ffmpegRuntimeDllCount = @($ffmpegRuntimeDlls).Count
    if ($ffmpegRuntimeDllCount -gt 0) {
        Write-Host "Bundled FFmpeg runtime DLLs: $ffmpegRuntimeDllCount"
    }
    else {
        Write-Host "Bundled FFmpeg as a single-file/static executable"
    }
}
else {
    Write-Warning 'Skipping FFmpeg sidecar because -AllowMissingSidecars was passed.'
}

if ($NoAirPlaySidecar) {
    Write-Host 'Skipping UxPlay sidecar because -NoAirPlaySidecar was passed.'
}
elseif ($null -ne $uxplay) {
    $uxplayTargetDir = Join-Path $publishDir 'tools\uxplay'
    New-Item -ItemType Directory -Path $uxplayTargetDir -Force | Out-Null
    if ($SlimSidecars) {
        Copy-Item -LiteralPath $uxplay -Destination (Join-Path $uxplayTargetDir 'uxplay-windows.exe') -Force
        Write-Host "Bundled UxPlay executable: $uxplay"
    }
    else {
        $uxplaySourceDir = Split-Path -Parent $uxplay
        Copy-DirectoryContents -SourceDirectory $uxplaySourceDir -DestinationDirectory $uxplayTargetDir
        Write-Host "Bundled UxPlay runtime: $uxplaySourceDir"
    }
}
else {
    Write-Warning 'Skipping UxPlay sidecar because -AllowMissingSidecars was passed.'
}

$licensesDir = Join-Path $publishDir 'licenses'
New-Item -ItemType Directory -Path $licensesDir -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $licensesDir 'PlayerDlna-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $publishDir 'THIRD-PARTY-NOTICES.md') -Force

$vlcPackageRoot = Join-Path $env:USERPROFILE '.nuget\packages\videolan.libvlc.windows\3.0.23.1'
Copy-LicenseIfPresent -SourcePath (Join-Path $vlcPackageRoot 'LICENSE') -DestinationPath (Join-Path $licensesDir 'VideoLAN.LibVLC.Windows-LICENSE.txt')
Copy-LicenseIfPresent -SourcePath (Join-Path $vlcPackageRoot 'COPYING') -DestinationPath (Join-Path $licensesDir 'VideoLAN.LibVLC.Windows-COPYING.txt')

$ffmpegExeDir = if ($null -ne $ffmpeg) { Split-Path -Parent $ffmpeg } else { $null }
$uxplayExeDir = if ($null -ne $uxplay) { Split-Path -Parent $uxplay } else { $null }
$ffmpegLicenseCandidates = @(
    (Join-Path $repoRoot 'third_party\ffmpeg-static\LICENSE.txt'),
    (Join-Path $repoRoot 'third_party\ffmpeg\LICENSE.txt'),
    (Join-Path $repoRoot 'third_party\ffmpeg\COPYING.LGPLv2.1'),
    (Join-Path $repoRoot 'third_party\ffmpeg\COPYING.GPLv3')
)
if ($null -ne $ffmpegExeDir) {
    $ffmpegLicenseCandidates += (Join-Path $ffmpegExeDir 'LICENSE.txt')
    $ffmpegLicenseCandidates += (Join-Path (Split-Path -Parent $ffmpegExeDir) 'LICENSE.txt')
}

$uxplayLicenseCandidates = @(
    (Join-Path $repoRoot 'third_party\uxplay\LICENSE'),
    (Join-Path $repoRoot 'third_party\uxplay\COPYING')
)
if ($null -ne $uxplayExeDir) {
    $uxplayLicenseCandidates += (Join-Path $uxplayExeDir 'LICENSE.rtf')
}

$ffmpegLicense = Resolve-File `
    -ExplicitPath $FfmpegLicensePath `
    -CandidatePaths $ffmpegLicenseCandidates
$uxplayLicense = Resolve-File `
    -ExplicitPath $UxPlayLicensePath `
    -CandidatePaths $uxplayLicenseCandidates

if ($null -eq $ffmpegLicense -and -not $AllowMissingThirdPartyLicenses) {
    throw "Missing FFmpeg license file. Pass -FfmpegLicensePath or use -AllowMissingThirdPartyLicenses for a local-only package."
}

if ($null -eq $uxplayLicense -and -not $AllowMissingThirdPartyLicenses -and -not $NoAirPlaySidecar) {
    throw "Missing UxPlay license file. Pass -UxPlayLicensePath or use -AllowMissingThirdPartyLicenses for a local-only package."
}

if ($null -ne $ffmpegLicense) {
    Copy-Item -LiteralPath $ffmpegLicense -Destination (Join-Path $licensesDir 'FFmpeg-LICENSE.txt') -Force
}
else {
    Write-Warning 'FFmpeg license was not bundled.'
}

if ($NoAirPlaySidecar) {
    Write-Host 'Skipping UxPlay license because AirPlay sidecar is not bundled.'
}
elseif ($null -ne $uxplayLicense) {
    Copy-Item -LiteralPath $uxplayLicense -Destination (Join-Path $licensesDir 'UxPlay-LICENSE.txt') -Force
}
else {
    Write-Warning 'UxPlay license was not bundled.'
}

$runtimeDescription = if ($NoAirPlaySidecar) {
    'x64 LibVLC, FFmpeg, and the .NET Desktop runtime files needed by the app'
}
else {
    'x64 LibVLC, FFmpeg, UxPlay, and the .NET Desktop runtime files needed by the app'
}

@"
PlayerDlna portable release

Run PlayerDlna.exe after extracting this entire folder.

This package includes $runtimeDescription.
Keep the folder layout intact, especially libvlc\ and tools\.

Diagnostics:
  PlayerDlna.exe --file-log
  PlayerDlna.exe --http-trace
  PlayerDlna.exe --diagnostic-log

See THIRD-PARTY-NOTICES.md and licenses\ for redistribution notices.
"@ | Set-Content -LiteralPath (Join-Path $publishDir 'README.txt') -Encoding UTF8

Write-Host "Creating zip: $zipPath"
Push-Location $stagingRoot
try {
    Compress-Archive -Path $packageName -DestinationPath $zipPath -CompressionLevel Optimal
}
finally {
    Pop-Location
}

if (-not $KeepStaging) {
    Remove-DirectoryIfPresent -Path $publishDir -AllowedRoot $outputRootFullPath
}

$zipItem = Get-Item -LiteralPath $zipPath
$zipSizeMb = [math]::Round($zipItem.Length / 1MB, 1)
Write-Host "Portable package created: $zipPath ($zipSizeMb MB)"
