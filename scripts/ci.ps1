#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version = '1.1.0',
    [string]$Commit = '',
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Solution = Join-Path $RepoRoot 'LightSourceMonitor.sln'
if (-not $Commit) {
    $Commit = & git -C $RepoRoot rev-parse --short HEAD 2>$null
    if (-not $Commit) { $Commit = 'nogit' }
}
$InformationalVersion = "$Version+$Commit"
$BuildTimeUtc = (Get-Date).ToUniversalTime().ToString('o')

function Invoke-Checked {
    param([Parameter(Mandatory = $true)][string[]]$Command)
    $executable = $Command[0]
    $arguments = $Command[1..($Command.Count - 1)]
    & $executable @arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $($Command -join ' ')" }
}

Write-Host "==> CI restore ($Version+$Commit)" -ForegroundColor Cyan
Invoke-Checked @('dotnet', 'restore', $Solution, '--nologo')
Write-Host '==> CI build (Windows x86)' -ForegroundColor Cyan
Invoke-Checked @('dotnet', 'build', $Solution, '-c', $Configuration, '--no-restore', '--nologo',
    "-p:Version=$Version", "-p:InformationalVersion=$InformationalVersion",
    "-p:GitCommit=$Commit", "-p:BuildTimeUtc=$BuildTimeUtc")
Write-Host '==> CI test' -ForegroundColor Cyan
Invoke-Checked @('dotnet', 'test', $Solution, '-c', $Configuration, '--no-build', '--nologo')
Write-Host '==> CI publish (self-contained win-x86)' -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'publish.ps1') -Configuration $Configuration -Version $Version -Commit $Commit
if ($LASTEXITCODE -ne 0) { throw "publish.ps1 failed ($LASTEXITCODE)" }
Write-Host '==> CI complete: dist/LightSourceMonitor*.zip' -ForegroundColor Green
