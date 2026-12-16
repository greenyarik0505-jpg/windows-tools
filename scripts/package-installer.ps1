<#
.SYNOPSIS
    Builds per-user self-contained installer archives for WindowsTools.
#>
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',
    [string]$Version = '0.2.0',
    [string]$OutputDir = 'artifacts'
)

$ErrorActionPreference = 'Stop'
$platform = if ($RuntimeIdentifier -eq 'win-arm64') { 'ARM64' } else { 'x64' }
$publishDir = Join-Path $OutputDir "publish-$RuntimeIdentifier"
$stageDir = Join-Path $OutputDir "installer-$RuntimeIdentifier"

dotnet publish src/WindowsTools.App/WindowsTools.App.csproj -c Release -r $RuntimeIdentifier -p:Platform=$platform --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
$appSubDir = Join-Path $stageDir 'app'
Copy-Item -Path $publishDir -Destination $appSubDir -Recurse -Force

@'
@echo off
"%~dp0app\WindowsTools.App.exe" --install
'@ | Set-Content -Path (Join-Path $stageDir 'Install-WindowsTools.cmd') -Encoding ASCII

$zipPath = Join-Path $OutputDir "WindowsTools-$Version-installer-$RuntimeIdentifier.zip"
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
Compress-Archive -Path "$stageDir\*" -DestinationPath $zipPath
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLower()
"$hash  $(Split-Path $zipPath -Leaf)" | Out-File "$zipPath.sha256" -Encoding ascii
Write-Output "Created installer bundle: $zipPath"
