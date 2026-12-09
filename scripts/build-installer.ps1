param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Version = "",
    [string]$OutputDir = "",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Version)) {
    $versionFile = Join-Path $repoRoot "version.txt"
    $Version = (Get-Content $versionFile -Raw).Trim()
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts"
}

$platform = if ($RuntimeIdentifier -eq "win-arm64") { "ARM64" } else { "x64" }
$publishDir = Join-Path $repoRoot "publish\$RuntimeIdentifier"

if (-not $SkipPublish) {
    $appProject = Join-Path $repoRoot "src\WindowsTools.App\WindowsTools.App.csproj"
    dotnet publish $appProject -c Release -r $RuntimeIdentifier -p:Platform=$platform --self-contained true -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

$iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue
$isccPath = if ($iscc) { $iscc.Source } else { Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $isccPath)) {
    throw "Inno Setup 6 (ISCC.exe) was not found."
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$issPath = Join-Path $repoRoot "installer\WindowsTools.iss"

& $isccPath "/DAppVersion=$Version" "/DArch=$RuntimeIdentifier" "/DPublishDir=$publishDir" "/DOutputDir=$OutputDir" $issPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE"
}

$setupExe = Join-Path $OutputDir "WindowsTools-v$Version-$RuntimeIdentifier-setup.exe"
if (-not (Test-Path $setupExe)) {
    throw "Expected installer output was not created: $setupExe"
}

$hash = (Get-FileHash $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
$setupName = Split-Path -Leaf $setupExe
"$hash  $setupName" | Out-File "$setupExe.sha256" -Encoding ascii
Write-Host "Built installer: $setupExe"
