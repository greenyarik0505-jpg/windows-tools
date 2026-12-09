<#
.SYNOPSIS
  Збирає і запускає WindowsTools, щоб ти перевірив свою функцію очима й руками.

.EXAMPLE
  .\scripts\run.ps1            # зібрати (Debug) і запустити
  .\scripts\run.ps1 -NoBuild   # запустити те, що вже зібрано
  .\scripts\run.ps1 -Release   # зібрати Release, як у релізі
#>
[CmdletBinding()]
param(
    [switch]$NoBuild,
    [switch]$Release
)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
$config = 'Debug'
if ($Release) { $config = 'Release' }

$running = Get-Process WindowsTools.App -ErrorAction SilentlyContinue
if ($running) {
    Write-Host 'Закриваю стару копію WindowsTools…' -ForegroundColor DarkGray
    $running | Stop-Process -Force
    Start-Sleep -Seconds 1
}

if (-not $NoBuild) {
    Write-Host "Збираю ($config)…" -ForegroundColor Cyan
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $out = dotnet build WindowsTools.slnx -c $config -p:Platform=x64 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Не збирається. Перші помилки:' -ForegroundColor Red
        $out | Select-String ' error ' | Select-Object -First 8 | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
        exit 1
    }
}

$exe = Get-ChildItem -Path "src\WindowsTools.App\bin\x64\$config" -Recurse -Filter WindowsTools.App.exe -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $exe) {
    Write-Host "Не знайшов WindowsTools.App.exe у src\WindowsTools.App\bin\x64\$config. Запусти без -NoBuild." -ForegroundColor Red
    exit 1
}

Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName
$logs = Join-Path $env:APPDATA 'WindowsTools\logs'
$settings = Join-Path $env:APPDATA 'WindowsTools\settings'

Write-Host ''
Write-Host 'WindowsTools запущено. Він живе в треї (біля годинника).' -ForegroundColor Green
Write-Host ''
Write-Host 'Що робити далі:' -ForegroundColor Cyan
Write-Host '  1. Знайди іконку біля годинника. Не видно? Натисни стрілку ^ — вона може бути схована там.'
Write-Host '  2. Клацни по іконці — відкриється панель. Шестерня вгорі — налаштування.'
Write-Host '  3. Відкрий свою функцію і натисни все, що написано в задачі в розділі «Задача готова, коли».'
Write-Host '  4. Перемкни мову (українська / English) і тему (світла / темна) — усе має виглядати нормально.'
Write-Host '  5. Закрий програму і запусти ще раз — твої налаштування мають зберегтися.
     Якщо в налаштуваннях уже є вимикачі модулів — вимкни свій і ввімкни знову.'
Write-Host '  6. Зроби скріншот: Win+Shift+S. Він знадобиться для PR.'
Write-Host ''
Write-Host "Журнал (якщо щось пішло не так): $logs" -ForegroundColor DarkGray
Write-Host "Налаштування (JSON):             $settings" -ForegroundColor DarkGray
Write-Host 'Закрити програму: права кнопка по іконці в треї → Вийти. Або запусти цей скрипт ще раз.' -ForegroundColor DarkGray
