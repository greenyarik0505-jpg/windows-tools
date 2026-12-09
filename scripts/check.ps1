<#
.SYNOPSIS
  Перевіряє твою зміну перед PR: що змінив агент, чи немає «червоних прапорців», збірка, тести, формат.

.DESCRIPTION
  Скрипт не замінює твої очі: він не бачить, як виглядає програма.
  Після нього обов'язково запусти .\scripts\run.ps1 і натисни свою функцію руками.

.EXAMPLE
  .\scripts\check.ps1          # повна перевірка (кілька хвилин)
  .\scripts\check.ps1 -Quick   # лише перевірка змін, без збірки (секунди)
#>
[CmdletBinding()]
param(
    [switch]$Quick
)

# Native git/dotnet write progress to stderr; 'Stop' would turn that into fake failures in Windows PowerShell 5.1.
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

$script:errors = 0
$script:warnings = 0

function Write-Step([string]$text) { Write-Host ''; Write-Host "=== $text ===" -ForegroundColor Cyan }
function Write-Ok([string]$text) { Write-Host "  [OK]       $text" -ForegroundColor Green }
function Write-Warn([string]$text) { $script:warnings++; Write-Host "  [УВАГА]    $text" -ForegroundColor Yellow }
function Write-Bad([string]$text) { $script:errors++; Write-Host "  [ПОМИЛКА]  $text" -ForegroundColor Red }
function Write-Hint([string]$text) { Write-Host "             $text" -ForegroundColor DarkGray }

# ---------------------------------------------------------------- 1. Branch
Write-Step '1. Гілка'
$branch = (git branch --show-current | Out-String).Trim()
if ($branch -eq 'main') {
    Write-Bad 'Ти на гілці main. У main працювати не можна.'
    Write-Hint 'Створи свою гілку: git switch -c feat/<модуль>-issue-<номер>'
}
elseif ($branch -notmatch '^(feat|fix|perf|refactor|docs|test|build|ci|chore|revert)/[a-z0-9][a-z0-9-]*$') {
    Write-Warn "Назва гілки '$branch' не за правилом <тип>/<модуль>-<опис>, наприклад feat/audio-issue-49"
}
else {
    Write-Ok "Гілка $branch"
}

git fetch -q origin main 2>$null
$base = (git merge-base HEAD origin/main 2>$null | Out-String).Trim()
if (-not $base) {
    Write-Bad 'Не вдалося знайти origin/main. Перевір інтернет і що ти в папці проєкту.'
    exit 1
}

# ---------------------------------------------------------------- 2. Files
Write-Step '2. Які файли змінено (порівняно з main)'
$files = @()
foreach ($line in (git diff --name-status $base)) {
    $parts = $line -split "`t"
    $status = $parts[0].Substring(0, 1)
    $path = $parts[$parts.Length - 1]
    $files += [pscustomobject]@{ Status = $status; Path = $path }
}
foreach ($path in (git ls-files --others --exclude-standard)) {
    $files += [pscustomobject]@{ Status = 'N'; Path = $path }
}

if ($files.Count -eq 0) {
    Write-Warn 'Змін немає. Можливо, ти не в тій гілці або агент нічого не записав.'
}
else {
    $names = @{ 'M' = 'змінено '; 'A' = 'додано  '; 'N' = 'новий   '; 'D' = 'ВИДАЛЕНО'; 'R' = 'перейменовано' }
    foreach ($f in $files) {
        $label = $names[$f.Status]
        if (-not $label) { $label = $f.Status }
        Write-Host "    $label  $($f.Path)"
    }
    Write-Hint 'Прочитай цей список. Кожен файл має бути пов''язаний з твоєю задачею.'
}

foreach ($f in $files) {
    $p = $f.Path
    if ($f.Status -eq 'D') {
        Write-Warn "Видалено файл $p. Ти точно просив це видалити?"
    }
    if ($p -match '(^|/)(bin|obj|\.vs)/') {
        Write-Bad "$p — це згенерований файл збірки, його не комітять."
    }
    if ($p -match '\.(pfx|p12|snk|key|pem)$' -or $p -match '(^|/)\.env' -or $p -match 'CLAUDE\.local\.md$' -or $p -match 'settings\.local\.json$') {
        Write-Bad "$p — схоже на секрет або особисті налаштування. Не комітити!"
    }
    if ($p -in @('CHANGELOG.md', 'version.txt', '.release-please-manifest.json')) {
        Write-Bad "$p змінює лише release-please. Поверни: git restore --source origin/main $p"
    }
    if ($p -match '^\.github/workflows/' -or $p -in @('Directory.Build.props', 'global.json', '.editorconfig')) {
        Write-Warn "$p — це налаштування всього проєкту. Такі зміни робимо окремим PR (тип build або ci)."
    }
    if ($p -eq 'Directory.Packages.props') {
        Write-Warn 'Додано або змінено NuGet-пакет. В описі PR поясни навіщо, яка ліцензія (має бути сумісна з MIT).'
    }
}

$modules = @{}
$shared = @{}
foreach ($f in $files) {
    $p = $f.Path
    if ($p -match '^src/Modules/WindowsTools\.Modules\.([^/]+)/') { $modules[$Matches[1]] = $true }
    elseif ($p -match '^tests/WindowsTools\.Modules\.([^/]+)\.Tests/') { $modules[$Matches[1]] = $true }
    elseif ($p -match '^(src|tests)/WindowsTools\.(Core|Interop|App)') { $shared[$Matches[2]] = $true }
}
if ($modules.Count -gt 1) {
    Write-Bad "Змінено кілька модулів: $($modules.Keys -join ', '). Один PR — один модуль. Чужий модуль не чіпаємо."
}
if ($modules.Count -ge 1 -and ($shared.ContainsKey('Core') -or $shared.ContainsKey('Interop'))) {
    Write-Warn "Разом із модулем змінено $((@($shared.Keys) | Where-Object { $_ -ne 'App' }) -join ' і '). Зміни в Core/Interop робимо окремим маленьким PR."
}

$stat = (git diff --shortstat $base | Out-String)
$changedLines = 0
foreach ($m in [regex]::Matches($stat, '(\d+) (insertion|deletion)')) { $changedLines += [int]$m.Groups[1].Value }
foreach ($f in $files | Where-Object { $_.Status -eq 'N' }) {
    if (Test-Path $f.Path -PathType Leaf) { $changedLines += @(Get-Content $f.Path -ErrorAction SilentlyContinue).Count }
}
if ($changedLines -gt 1000) {
    Write-Bad "Змінено ~$changedLines рядків. Це завеликий PR: його ніхто не зможе нормально перевірити. Розбий на кілька."
}
elseif ($changedLines -gt 400) {
    Write-Warn "Змінено ~$changedLines рядків. Орієнтир — до 400. Подумай, чи можна розбити."
}
elseif ($files.Count -gt 0) {
    Write-Ok "Розмір зміни: ~$changedLines рядків"
}

# ---------------------------------------------------------------- 3. Red flags in added lines
Write-Step '3. Червоні прапорці в новому коді'
$added = New-Object System.Collections.Generic.List[object]
$current = $null
foreach ($line in (git diff -U0 $base -- '*.cs' '*.xaml' '*.csproj')) {
    if ($line.StartsWith('+++ ')) { $current = $line.Substring(4) -replace '^b/', ''; continue }
    if ($line.StartsWith('+') -and $current) { $added.Add([pscustomobject]@{ File = $current; Text = $line.Substring(1) }) }
}
foreach ($f in $files | Where-Object { $_.Status -eq 'N' -and $_.Path -match '\.(cs|xaml|csproj)$' }) {
    foreach ($text in @(Get-Content $f.Path -Encoding UTF8 -ErrorAction SilentlyContinue)) {
        $added.Add([pscustomobject]@{ File = $f.Path; Text = $text })
    }
}

$rules = @(
    @{ Bad = $true;  Pattern = '#pragma\s+warning\s+disable'; Files = '\.cs$'; Why = 'Глушить попередження. Попередження треба виправити, а не сховати.' },
    @{ Bad = $true;  Pattern = '\[(DllImport|LibraryImport)'; Files = '\.cs$'; Why = 'Ручний DllImport заборонений. Win32 — лише через CsWin32 у WindowsTools.Interop.' },
    @{ Bad = $true;  Pattern = 'Skip\s*='; Files = '^tests/'; Why = 'Тест вимкнено. Вимикати тести, щоб «позеленіло», не можна.' },
    @{ Bad = $false; Pattern = 'catch\s*(\([^)]*\))?\s*\{\s*\}'; Files = '\.cs$'; Why = 'Порожній catch: помилку тихо проковтнули, і ніхто про неї не дізнається.' },
    @{ Bad = $false; Pattern = '\.Result\b|\.Wait\(\)|Thread\.Sleep'; Files = '\.cs$'; Why = 'Блокує потік. Якщо це UI — програма зависне. Використовуй await.' },
    @{ Bad = $false; Pattern = '(File|Directory)\.Delete|DeleteSubKey'; Files = '\.cs$'; Why = 'Код ВИДАЛЯЄ файли або ключі реєстру. Перевір двічі, що саме і чи не зачепить чужого.' },
    @{ Bad = $false; Pattern = 'TODO|FIXME|NotImplementedException'; Files = '\.cs$'; Why = 'Недороблене місце. У PR, що закриває задачу, такого бути не має.' },
    @{ Bad = $false; Pattern = '[А-Яа-яІіЇїЄєҐґ]'; Files = '^src/.*\.cs$'; Why = 'Кирилиця в коді. Тексти для екрана — у .resw, коментарі — англійською.' },
    @{ Bad = $false; Pattern = '\b(Text|Content|Header|PlaceholderText|Title|OnContent|OffContent)="[^"{]*\p{L}'; Files = '\.xaml$'; Why = 'Текст прямо в XAML. Тексти — у .resw (uk-UA та en-US).' }
)

$found = $false
foreach ($rule in $rules) {
    $hits = @($added | Where-Object { $_.File -match $rule.Files -and $_.Text -match $rule.Pattern })
    if ($hits.Count -eq 0) { continue }
    $found = $true
    if ($rule.Bad) { Write-Bad $rule.Why } else { Write-Warn $rule.Why }
    foreach ($hit in $hits | Select-Object -First 5) {
        $snippet = $hit.Text.Trim()
        if ($snippet.Length -gt 90) { $snippet = $snippet.Substring(0, 90) + '…' }
        Write-Hint "$($hit.File): $snippet"
    }
    if ($hits.Count -gt 5) { Write-Hint "…і ще $($hits.Count - 5)" }
}
if (-not $found) { Write-Ok 'Явних червоних прапорців не знайдено' }

# ---------------------------------------------------------------- 4. Translations
Write-Step '4. Переклади (.resw): українська й англійська мають однакові ключі'
$reswFiles = Get-ChildItem -Path src -Recurse -Filter *.resw | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
$groups = $reswFiles | Group-Object { $_.FullName -replace '\\(en-US|uk-UA)\\', '\LANG\' }
$reswOk = $true
foreach ($g in $groups) {
    $en = $g.Group | Where-Object { $_.FullName -match '\\en-US\\' } | Select-Object -First 1
    $uk = $g.Group | Where-Object { $_.FullName -match '\\uk-UA\\' } | Select-Object -First 1
    $short = ($g.Name -replace [regex]::Escape($repo + '\'), '')
    if (-not $en -or -not $uk) {
        Write-Bad "$short — є лише одна мова. Потрібні обидві: en-US і uk-UA."
        $reswOk = $false
        continue
    }
    $enKeys = @(([xml](Get-Content $en.FullName -Raw -Encoding UTF8)).root.data | ForEach-Object { $_.name })
    $ukKeys = @(([xml](Get-Content $uk.FullName -Raw -Encoding UTF8)).root.data | ForEach-Object { $_.name })
    $onlyEn = @($enKeys | Where-Object { $ukKeys -notcontains $_ })
    $onlyUk = @($ukKeys | Where-Object { $enKeys -notcontains $_ })
    if ($onlyEn.Count -gt 0) { Write-Bad "$short — немає українського перекладу для: $($onlyEn -join ', ')"; $reswOk = $false }
    if ($onlyUk.Count -gt 0) { Write-Bad "$short — немає англійського перекладу для: $($onlyUk -join ', ')"; $reswOk = $false }
}
if ($reswOk) { Write-Ok "Ключі збігаються ($($groups.Count) наборів рядків)" }

# ---------------------------------------------------------------- 5. Build, test, format
if ($Quick) {
    Write-Step '5. Збірка, тести, формат — ПРОПУЩЕНО (-Quick)'
    Write-Warn 'Перед PR запусти без -Quick.'
}
else {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    Get-Process WindowsTools.App -ErrorAction SilentlyContinue | Stop-Process -Force

    Write-Step '5. Збірка (dotnet build)'
    $out = dotnet build WindowsTools.slnx -c Release -p:Platform=x64 2>&1
    if ($LASTEXITCODE -eq 0) { Write-Ok 'Збирається' }
    else {
        Write-Bad 'Не збирається. Перші помилки:'
        $out | Select-String ' error ' | Select-Object -First 8 | ForEach-Object { Write-Hint ($_.Line.Trim()) }
        Write-Hint 'Скопіюй першу помилку агенту і попроси пояснити її простими словами перед виправленням.'
    }

    if ($LASTEXITCODE -eq 0) {
        Write-Step '6. Тести (dotnet test)'
        $out = dotnet test WindowsTools.slnx -c Release -p:Platform=x64 --no-build 2>&1
        $summary = $out | Select-String 'Passed!|Failed!'
        $summary | ForEach-Object { Write-Hint ($_.Line.Trim()) }
        if ($LASTEXITCODE -eq 0) { Write-Ok 'Усі тести пройшли' }
        else {
            Write-Bad 'Є тести, що впали:'
            $out | Select-String '\[FAIL\]' | Select-Object -First 8 | ForEach-Object { Write-Hint ($_.Line.Trim()) }
        }
    }

    Write-Step '7. Формат коду (dotnet format)'
    dotnet format WindowsTools.slnx --verify-no-changes --no-restore *> $null
    if ($LASTEXITCODE -eq 0) { Write-Ok 'Формат правильний' }
    else {
        Write-Bad 'Формат неправильний. Виправ одною командою: dotnet format WindowsTools.slnx'
        Write-Hint 'Потім запусти перевірку ще раз.'
    }
}

# ---------------------------------------------------------------- Summary
Write-Host ''
Write-Host '==================================================' -ForegroundColor Cyan
if ($script:errors -gt 0) {
    Write-Host "  ПОМИЛОК: $script:errors, попереджень: $script:warnings" -ForegroundColor Red
    Write-Host '  Виправ усі [ПОМИЛКА], потім запусти перевірку ще раз.' -ForegroundColor Red
}
elseif ($script:warnings -gt 0) {
    Write-Host "  Помилок немає, попереджень: $script:warnings" -ForegroundColor Yellow
    Write-Host '  Переглянь кожне [УВАГА]: виправ або поясни в описі PR, чому так треба.' -ForegroundColor Yellow
}
else {
    Write-Host '  Автоматична перевірка пройдена.' -ForegroundColor Green
}
Write-Host ''
Write-Host '  Скрипт НЕ бачить, як виглядає програма.' -ForegroundColor Cyan
Write-Host '  Запусти .\scripts\run.ps1, натисни свою функцію руками і зроби скріншот (Win+Shift+S).' -ForegroundColor Cyan
Write-Host '==================================================' -ForegroundColor Cyan

if ($script:errors -gt 0) { exit 1 }
exit 0
