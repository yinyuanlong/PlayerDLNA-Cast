param(
    [string]$SolutionPath = (Join-Path $PSScriptRoot '..\PlayerDlna.sln'),
    [string]$ReceiverExePath = '',
    [string]$ReceiverArguments = '',
    [string[]]$ReceiverArgumentList = @(),
    [string]$LogDirectory = (Join-Path $env:TEMP 'PlayerDlna-AirPlayPoC'),
    [switch]$SkipBuild,
    [switch]$VisibleWindow
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-Section {
    param([string]$Message)
    Write-Host ""
    Write-Host $Message -ForegroundColor Cyan
}

function Test-BonjourService {
    $serviceNames = @('Bonjour Service', 'mDNSResponder')

    foreach ($name in $serviceNames) {
        try {
            $service = Get-Service -Name $name -ErrorAction Stop
            return $service
        }
        catch {
        }
    }

    return $null
}

if (-not $SkipBuild) {
    Write-Section 'Building solution'
    dotnet build $SolutionPath
}

$bonjour = Test-BonjourService
if ($null -eq $bonjour) {
    Write-Warning 'Bonjour or mDNSResponder service was not found. AirPlay discovery may fail.'
}
elseif ($bonjour.Status -ne 'Running') {
    Write-Warning "Detected '$($bonjour.DisplayName)' but it is $($bonjour.Status). Start it before testing."
}
else {
    Write-Host "Detected Bonjour service: $($bonjour.DisplayName)" -ForegroundColor Green
}

if ([string]::IsNullOrWhiteSpace($ReceiverExePath)) {
    Write-Section 'No receiver supplied'
    Write-Host 'Build finished. Supply -ReceiverExePath to launch a sidecar receiver and capture logs.'
    return
}

if (-not (Test-Path -LiteralPath $ReceiverExePath)) {
    throw "Receiver executable not found: $ReceiverExePath"
}

New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null

$stdoutPath = Join-Path $LogDirectory 'receiver.stdout.log'
$stderrPath = Join-Path $LogDirectory 'receiver.stderr.log'

Write-Section 'Starting receiver'
Write-Host "Executable: $ReceiverExePath"
if ($ReceiverArgumentList.Count -gt 0) {
    Write-Host "Arguments: $($ReceiverArgumentList -join ' ')"
}
elseif (-not [string]::IsNullOrWhiteSpace($ReceiverArguments)) {
    Write-Host "Arguments: $ReceiverArguments"
}
Write-Host "Logs: $LogDirectory"

$argumentList = if ($ReceiverArgumentList.Count -gt 0) {
    $ReceiverArgumentList
}
elseif ([string]::IsNullOrWhiteSpace($ReceiverArguments)) {
    @()
}
else {
    $ReceiverArguments
}

$startParams = @{
    FilePath = $ReceiverExePath
    ArgumentList = $argumentList
    PassThru = $true
    RedirectStandardOutput = $stdoutPath
    RedirectStandardError = $stderrPath
}

if (-not $VisibleWindow) {
    $startParams.WindowStyle = 'Hidden'
}

$process = Start-Process @startParams
Write-Host "Receiver process id: $($process.Id)"
Write-Host 'Press Ctrl+C to stop this script.'

try {
    Wait-Process -Id $process.Id
}
finally {
    Write-Section 'Receiver logs'
    if (Test-Path -LiteralPath $stdoutPath) {
        Get-Content -LiteralPath $stdoutPath -Tail 50
    }
    if (Test-Path -LiteralPath $stderrPath) {
        Get-Content -LiteralPath $stderrPath -Tail 50
    }
}
