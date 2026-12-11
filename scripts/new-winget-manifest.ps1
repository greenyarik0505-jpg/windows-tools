<#
.SYNOPSIS
    Generates WinGet v1.6.0 manifests for WindowsTools from release installer ZIP hashes.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [Parameter(Mandatory = $true)]
    [string]$X64InstallerPath,
    [string]$Arm64InstallerPath,
    [string]$PackageId = 'WindowsTools.WindowsTools',
    [string]$OutputDir = 'artifacts/winget'
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $X64InstallerPath)) { throw "Missing x64 installer file: $X64InstallerPath" }

$cleanVersion = $Version.TrimStart('v')
$x64Hash = (Get-FileHash $X64InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
$x64Url = "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v$cleanVersion/$(Split-Path $X64InstallerPath -Leaf)"

$targetDir = Join-Path $OutputDir "$($PackageId.Replace('.', '/'))/$cleanVersion"
New-Item -ItemType Directory -Path $targetDir -Force | Out-Null

$versionYaml = @"
PackageIdentifier: $PackageId
PackageVersion: $cleanVersion
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.6.0
"@

$localeYaml = @"
PackageIdentifier: $PackageId
PackageVersion: $cleanVersion
PackageLocale: en-US
Publisher: WindowsTools
PackageName: WindowsTools
License: MIT
ShortDescription: Open-source Windows 11 tray utility suite with modular tools and Island overlay.
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@

$installersYaml = @"
PackageIdentifier: $PackageId
PackageVersion: $cleanVersion
Scope: user
InstallerType: zip
NestedInstallerType: portable
NestedInstallerFiles:
  - RelativeFilePath: app\WindowsTools.App.exe
    PortableCommandAlias: windowstools
Installers:
  - Architecture: x64
    InstallerUrl: $x64Url
    InstallerSha256: $x64Hash
"@

if ($Arm64InstallerPath -and (Test-Path $Arm64InstallerPath)) {
    $armHash = (Get-FileHash $Arm64InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
    $armUrl = "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v$cleanVersion/$(Split-Path $Arm64InstallerPath -Leaf)"
    $installersYaml += @"

  - Architecture: arm64
    InstallerUrl: $armUrl
    InstallerSha256: $armHash
"@
}

$installersYaml += @"

ManifestType: installer
ManifestVersion: 1.6.0
"@

Set-Content -Path (Join-Path $targetDir "$PackageId.yaml") -Value $versionYaml -Encoding utf8
Set-Content -Path (Join-Path $targetDir "$PackageId.locale.en-US.yaml") -Value $localeYaml -Encoding utf8
Set-Content -Path (Join-Path $targetDir "$PackageId.installer.yaml") -Value $installersYaml -Encoding utf8
Write-Output "Generated WinGet manifests in: $targetDir"
