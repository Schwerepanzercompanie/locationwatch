#Requires -Version 5.1
<#
.SYNOPSIS
    LocationWatch - контроль попыток определить местоположение на Windows 11.

.DESCRIPTION
    Консольная версия. Логика находится в LocationWatch.Core.ps1.
    Скрипт только читает состояние системы.

    Режимы:
      Audit     оценка со светофором: green / yellow / red и список проблем.
      Snapshot  полный снимок конфигурации в JSON.
      Watch     мониторинг изменений в реальном времени.
      Baseline  сохранить эталон.
      Diff      сравнить с эталоном (код 2 при критичных изменениях).
      Report    markdown-отчёт по журналу событий.
      SelfTest  проверка детекторов.

.EXAMPLE
    pwsh -File .\LocationWatch.ps1 -Mode Audit

.EXAMPLE
    pwsh -File .\LocationWatch.ps1 -Mode Audit -NetworkCheck

.EXAMPLE
    pwsh -File .\LocationWatch.ps1 -Mode Watch
#>
[CmdletBinding()]
param(
    [ValidateSet('Audit', 'Snapshot', 'Watch', 'Baseline', 'Diff', 'Report', 'SelfTest')]
    [string]$Mode = 'Audit',

    [int]$IntervalSec = 0,
    [int]$DurationSec = 0,
    [int]$Days = 7,

    [string]$OutDir = '',
    [string]$ConfigPath = '',

    [switch]$NetworkCheck
)

$ErrorActionPreference = 'Continue'

# Windows PowerShell 5.1 не раскрывает $PSScriptRoot в значениях параметров по умолчанию
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
if (-not $ConfigPath) { $ConfigPath = Join-Path $PSScriptRoot 'locationwatch.config.json' }

. (Join-Path $PSScriptRoot 'LocationWatch.Core.ps1')

$Config = Get-LocationWatchConfig -ConfigPath $ConfigPath
if (-not $NetworkCheck -and $Config.networkCheck) { $NetworkCheck = $true }

if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$script:EventsFile = Join-Path $OutDir ('events-{0}.jsonl' -f (Get-Date -Format 'yyyyMMdd'))

if ($IntervalSec -le 0) { $IntervalSec = [int]$Config.intervalSec }
if ($IntervalSec -lt 1) { $IntervalSec = 3 }

# --------------------------------------------------------------------------
# Журнал событий
# --------------------------------------------------------------------------

function Write-Event {
    param(
        [Parameter(Mandatory)][string]$Type,
        [Parameter(Mandatory)][string]$Severity,
        [Parameter(Mandatory)][string]$Message,
        [hashtable]$Data = @{}
    )

    $evt = [ordered]@{
        ts       = (Get-Date).ToString('o')
        type     = $Type
        severity = $Severity
        message  = $Message
        data     = $Data
    }

    try {
        ($evt | ConvertTo-Json -Depth 6 -Compress) | Add-Content -LiteralPath $script:EventsFile -Encoding utf8
    }
    catch { }

    $color = switch ($Severity) {
        'high'   { 'Red' }
        'medium' { 'Yellow' }
        default  { 'DarkGray' }
    }
    Write-Host ('[{0}] {1,-6} {2}' -f (Get-Date -Format 'HH:mm:ss'), $Severity.ToUpper(), $Message) -ForegroundColor $color
}

# --------------------------------------------------------------------------
# Аудит
# --------------------------------------------------------------------------

function Show-Audit {
    param($Result)

    $titles = @{
        green  = 'ВСЁ ЧИСТО'
        yellow = 'ЕСТЬ ЗАМЕЧАНИЯ'
        red    = 'ЕСТЬ ПРОБЛЕМЫ'
    }
    $colors = @{
        green  = 'Green'
        yellow = 'Yellow'
        red    = 'Red'
    }

    Write-Host ''
    Write-Host ('========== {0} ==========' -f $titles[$Result.verdict]) -ForegroundColor $colors[$Result.verdict]
    Write-Host ('  критичных: {0}, предупреждений: {1}, справочно: {2}' -f $Result.counts.critical, $Result.counts.warning, $Result.counts.info)
    Write-Host ''

    foreach ($finding in ($Result.findings | Where-Object { $_.severity -ne 'info' })) {
        $c = if ($finding.severity -eq 'critical') { 'Red' } elseif ($finding.severity -eq 'warning') { 'Yellow' } else { 'Gray' }
        $mark = if ($finding.severity -eq 'critical') { '[!!]' } else { '[! ]' }
        Write-Host ('{0} {1}' -f $mark, $finding.title) -ForegroundColor $c
        Write-Host ('     {0}' -f $finding.detail) -ForegroundColor DarkGray
        Write-Host ('     → {0}' -f $finding.fix) -ForegroundColor DarkCyan
    }

    if ($Result.counts.critical -eq 0 -and $Result.counts.warning -eq 0) {
        Write-Host '  Проблем не найдено.' -ForegroundColor Green
    }

    $context = @($Result.findings | Where-Object { $_.severity -eq 'info' })
    if ($context.Count -gt 0) {
        Write-Host ''
        Write-Host 'Справочно:' -ForegroundColor DarkGray
        foreach ($finding in $context) {
            Write-Host ('  · {0}' -f $finding.title) -ForegroundColor DarkGray
        }
    }
}

function Invoke-Audit {
    $result = Invoke-LocationAudit -Config $Config -NetworkCheck:$NetworkCheck -Progress {
        param($percent, $message)
        Write-Progress -Activity 'LocationWatch' -Status $message -PercentComplete $percent
    }
    Write-Progress -Activity 'LocationWatch' -Completed

    Show-Audit -Result $result

    $path = Join-Path $OutDir ('audit-{0}.json' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding utf8
    Write-Host ''
    Write-Host "Результат сохранён: $path" -ForegroundColor Green
}

# --------------------------------------------------------------------------
# Snapshot
# --------------------------------------------------------------------------

function Show-Snapshot {
    param($Snapshot)

    Write-Host ''
    Write-Host '=== Windows: служба определения местоположения ===' -ForegroundColor Cyan
    Write-Host ('  служба lfsvc      : {0} ({1})' -f $Snapshot.service.status, $Snapshot.service.startType)
    Write-Host ('  мастер-переключатель (machine/user): {0} / {1}' -f $Snapshot.switch.machineAllow, $Snapshot.switch.userAllow)

    Write-Host ''
    Write-Host '=== Приложения с доступом к геолокации ===' -ForegroundColor Cyan
    $groups = @{}
    foreach ($key in $Snapshot.consent.Keys) {
        $item = $Snapshot.consent[$key]
        $parts = $key -split '\|', 2
        $app = $parts[1]
        if ($app -like '*\*') { $app = Split-Path -Leaf $app }

        $groupKey = "$($parts[0])|$app"
        if (-not $groups.ContainsKey($groupKey)) {
            $groups[$groupKey] = [pscustomobject]@{
                Scope = $parts[0]; App = $app; Setting = $item.value; LastUsed = $null; Count = 0
            }
        }
        $g = $groups[$groupKey]
        $g.Count++
        if ($item.start -and (-not $g.LastUsed -or $item.start -gt $g.LastUsed)) { $g.LastUsed = $item.start }
    }

    @($groups.Values | Sort-Object Scope, App | ForEach-Object {
        [pscustomobject]@{
            Scope    = $_.Scope
            App      = $_.App
            Setting  = $_.Setting
            LastUsed = if ($_.LastUsed) { ([datetime]::Parse($_.LastUsed)).ToString('yyyy-MM-dd HH:mm') } else { '' }
            Copies   = if ($_.Count -gt 1) { $_.Count } else { '' }
        }
    }) | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

    Write-Host ''
    Write-Host '=== Браузеры: геолокация по профилям ===' -ForegroundColor Cyan
    @($Snapshot.browsers.Keys | ForEach-Object {
        $s = $Snapshot.browsers[$_]
        [pscustomobject]@{
            Profile    = $_
            Mode       = (Get-GeoModeName $s.default)
            Exceptions = $(if ($s.exceptions.Count -gt 0) { ($s.exceptions.Keys -join '; ') } else { '' })
        }
    }) | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

    Write-Host ''
    Write-Host '=== Расширения с широкими правами ===' -ForegroundColor Cyan
    $ext = @($Snapshot.extensions | Where-Object { $_.allUrls -or $_.canDebug -or $_.nativeMessaging })
    if ($ext.Count -gt 0) {
        $ext | Select-Object browser, profile, name, version, allUrls, canDebug, nativeMessaging |
            Format-Table -AutoSize | Out-String -Width 200 | Write-Host
    }
    else { Write-Host '  не найдено' -ForegroundColor DarkGray }

    Write-Host ''
    Write-Host '=== Native messaging хосты ===' -ForegroundColor Cyan
    if ($Snapshot.nativeHosts.Count -gt 0) { $Snapshot.nativeHosts.Keys | ForEach-Object { Write-Host ('  {0}' -f $_) } }
    else { Write-Host '  не найдено' -ForegroundColor DarkGray }

    Write-Host ''
    Write-Host '=== Сигналы региона ===' -ForegroundColor Cyan
    Write-Host ('  часовой пояс : {0} (UTC{1})' -f $Snapshot.region.timeZone, $Snapshot.region.utcOffset)
    Write-Host ('  локаль       : {0}' -f $Snapshot.region.locale)
    Write-Host ('  страна       : {0} ({1})' -f $Snapshot.region.nationIso, $Snapshot.region.nationCode)

    Write-Host ''
    Write-Host '=== Процессы из списка наблюдения ===' -ForegroundColor Cyan
    if ($Snapshot.processes.Count -gt 0) {
        $Snapshot.processes | Select-Object pid, process, path | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
    }
    else { Write-Host '  не запущены' -ForegroundColor DarkGray }
}

function Invoke-Snapshot {
    $snapshot = Get-FullSnapshot -Config $Config
    $path = Join-Path $OutDir ('snapshot-{0}.json' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $snapshot | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding utf8
    Show-Snapshot -Snapshot $snapshot
    Write-Host ''
    Write-Host "Снимок сохранён: $path" -ForegroundColor Green
}

# --------------------------------------------------------------------------
# Watch
# --------------------------------------------------------------------------

function Invoke-Watch {
    Write-Host ''
    Write-Host 'LocationWatch: мониторинг запущен' -ForegroundColor Cyan
    Write-Host ('  интервал : {0} с' -f $IntervalSec)
    Write-Host ('  журнал   : {0}' -f $script:EventsFile)
    Write-Host '  остановка: Ctrl+C'
    Write-Host ''

    $previousConsent = Get-ConsentSnapshot
    $previousBrowsers = Get-BrowserGeoSettings -UseCache
    $previousHosts = Get-NativeHosts
    $previousProcs = Get-WatchedProcesses -Config $Config
    $previousSwitch = Get-LocationSwitch

    Write-Event -Type 'watch.start' -Severity 'low' -Message 'Мониторинг запущен' -Data @{
        intervalSec = $IntervalSec
        allowApps   = @($previousConsent.Values | Where-Object { $_.value -eq 'Allow' }).Count
    }

    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

    try {
        while ($true) {
            Start-Sleep -Seconds $IntervalSec

            $currentConsent = Get-ConsentSnapshot
            foreach ($e in (Compare-ConsentState -Previous $previousConsent -Current $currentConsent)) {
                Write-Event -Type $e.type -Severity $e.severity -Message $e.message -Data $e.data
            }
            $previousConsent = $currentConsent

            $currentSwitch = Get-LocationSwitch
            if ([string]$previousSwitch.machineAllow -ne [string]$currentSwitch.machineAllow) {
                Write-Event -Type 'switch.changed' -Severity 'high' `
                    -Message ("Мастер-переключатель геолокации изменён: {0} -> {1}" -f $previousSwitch.machineAllow, $currentSwitch.machineAllow) `
                    -Data @{ from = $previousSwitch.machineAllow; to = $currentSwitch.machineAllow }
            }
            $previousSwitch = $currentSwitch

            if ($Config.watchChrome) {
                $currentBrowsers = Get-BrowserGeoSettings -UseCache
                foreach ($e in (Compare-BrowserState -Previous $previousBrowsers -Current $currentBrowsers)) {
                    Write-Event -Type $e.type -Severity $e.severity -Message $e.message -Data $e.data
                }
                $previousBrowsers = $currentBrowsers
            }

            if ($Config.watchNativeHosts) {
                $currentHosts = Get-NativeHosts
                foreach ($name in $currentHosts.Keys) {
                    if (-not $previousHosts.Contains($name)) {
                        Write-Event -Type 'nativehost.new' -Severity 'medium' -Message "Зарегистрирован native messaging хост: $name" -Data @{ name = $name }
                    }
                }
                $previousHosts = $currentHosts
            }

            if ($Config.watchProcesses) {
                $currentProcs = Get-WatchedProcesses -Config $Config
                foreach ($pidKey in $currentProcs.Keys) {
                    if (-not $previousProcs.Contains($pidKey)) {
                        $p = $currentProcs[$pidKey]
                        Write-Event -Type 'process.started' -Severity 'low' `
                            -Message ("Запущен наблюдаемый процесс: {0} (PID {1})" -f $p.name, $p.pid) `
                            -Data @{ pid = $p.pid; name = $p.name; path = $p.path }
                    }
                }
                $previousProcs = $currentProcs
            }

            if ($DurationSec -gt 0 -and $stopwatch.Elapsed.TotalSeconds -ge $DurationSec) { break }
        }
    }
    finally {
        $stopwatch.Stop()
        Write-Event -Type 'watch.stop' -Severity 'low' -Message ('Мониторинг остановлен, отработано {0:N0} с' -f $stopwatch.Elapsed.TotalSeconds)
        Write-Host ''
        Write-Host 'Мониторинг остановлен.' -ForegroundColor Cyan
    }
}

# --------------------------------------------------------------------------
# Baseline / Diff
# --------------------------------------------------------------------------

function Get-BaselinePath { return (Join-Path $OutDir 'baseline.json') }

function Invoke-Baseline {
    $snapshot = Get-FullSnapshot -Config $Config
    $path = Get-BaselinePath
    $snapshot | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding utf8
    Write-Host "Эталон сохранён: $path" -ForegroundColor Green
    Write-Host ('  записей доступа: {0}, расширений: {1}, профилей браузеров: {2}' -f $snapshot.consent.Count, $snapshot.extensions.Count, $snapshot.browsers.Count)
}

function Invoke-Diff {
    $path = Get-BaselinePath
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host 'Эталон не найден. Сначала выполните: -Mode Baseline' -ForegroundColor Yellow
        exit 1
    }

    $baseline = Get-Content -LiteralPath $path -Raw -Encoding utf8 | ConvertFrom-Json
    $current = Get-FullSnapshot -Config $Config

    $prevConsent = ConvertTo-HashtableDeep $baseline.consent
    $prevBrowsers = ConvertTo-HashtableDeep $baseline.browsers

    $events = @()
    $events += Compare-ConsentState -Previous $prevConsent -Current $current.consent
    $events += Compare-BrowserState -Previous $prevBrowsers -Current $current.browsers

    Write-Host ''
    Write-Host ('Сравнение с эталоном от {0}' -f $baseline.generatedAt) -ForegroundColor Cyan

    if ($events.Count -eq 0) {
        Write-Host '  изменений нет' -ForegroundColor Green
        exit 0
    }

    foreach ($e in $events) {
        $color = if ($e.severity -eq 'high') { 'Red' } elseif ($e.severity -eq 'medium') { 'Yellow' } else { 'DarkGray' }
        Write-Host ('  [{0}] {1}' -f $e.severity.ToUpper(), $e.message) -ForegroundColor $color
    }

    $reportPath = Join-Path $OutDir ('diff-{0}.md' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $lines = @("# LocationWatch: изменения с эталона от $($baseline.generatedAt)", '')
    foreach ($e in $events) { $lines += ('- **{0}** {1}' -f $e.severity, $e.message) }
    $lines | Set-Content -LiteralPath $reportPath -Encoding utf8
    Write-Host ''
    Write-Host "Отчёт: $reportPath" -ForegroundColor Green

    if (@($events | Where-Object { $_.severity -eq 'high' }).Count -gt 0) { exit 2 }
}

# --------------------------------------------------------------------------
# Report
# --------------------------------------------------------------------------

function Invoke-Report {
    $files = @(Get-ChildItem -LiteralPath $OutDir -Filter 'events-*.jsonl' -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -ge (Get-Date).AddDays(-$Days) })

    if ($files.Count -eq 0) {
        Write-Host "Нет журналов событий за последние $Days дней." -ForegroundColor Yellow
        exit 1
    }

    $events = @()
    foreach ($f in $files) {
        foreach ($line in (Get-Content -LiteralPath $f.FullName -Encoding utf8)) {
            if (-not $line.Trim()) { continue }
            try { $events += ($line | ConvertFrom-Json) } catch { }
        }
    }

    if ($events.Count -eq 0) { Write-Host 'Событий нет.' -ForegroundColor Yellow; exit 1 }

    $high = @($events | Where-Object severity -eq 'high')
    $medium = @($events | Where-Object severity -eq 'medium')

    $lines = @(
        '# LocationWatch: отчёт', '',
        ('Сформирован: {0}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm')),
        ('Период: последние {0} дн.' -f $Days), '',
        '## Сводка', '',
        ('- всего событий: {0}' -f $events.Count),
        ('- критичных: {0}' -f $high.Count),
        ('- средних: {0}' -f $medium.Count), ''
    )

    $lines += '## Все события', '', '| Время | Уровень | Тип | Событие |', '|---|---|---|---|'
    foreach ($e in ($events | Sort-Object ts | Select-Object -Last 500)) {
        $lines += ('| {0} | {1} | {2} | {3} |' -f ([datetime]$e.ts).ToString('MM-dd HH:mm:ss'), $e.severity, $e.type, ($e.message -replace '\|', '\|'))
    }

    $path = Join-Path $OutDir ('report-{0}.md' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $lines | Set-Content -LiteralPath $path -Encoding utf8

    Write-Host ('Событий: {0}, высоких: {1}, средних: {2}' -f $events.Count, $high.Count, $medium.Count)
    Write-Host "Отчёт: $path" -ForegroundColor Green
}

# --------------------------------------------------------------------------
# SelfTest
# --------------------------------------------------------------------------

function Test-Assert {
    param([bool]$Condition, [string]$Label)
    if ($Condition) { Write-Host ('  ok   {0}' -f $Label) -ForegroundColor Green }
    else { Write-Host ('  FAIL {0}' -f $Label) -ForegroundColor Red; $script:SelfTestFailures++ }
}

function Invoke-SelfTest {
    Write-Host 'LocationWatch: самопроверка детекторов' -ForegroundColor Cyan
    $script:SelfTestFailures = 0
    $now = (Get-Date).ToString('o')

    $prevConsent = [ordered]@{ 'User|AppA' = [ordered]@{ value = 'Allow'; explicit = $true; start = $null; stop = $null } }
    $currConsent = [ordered]@{
        'User|AppA'                 = [ordered]@{ value = 'Deny'; explicit = $true; start = $now; stop = $null }
        'NonPackaged|C:\x\evil.exe' = [ordered]@{ value = 'Allow'; explicit = $true; start = $null; stop = $null }
    }

    $events = @(Compare-ConsentState -Previous $prevConsent -Current $currConsent)
    $types = @($events | ForEach-Object { $_.type })

    Test-Assert ($types -contains 'consent.new') 'новое разрешение обнаружено'
    Test-Assert ((($events | Where-Object type -eq 'consent.new').severity) -eq 'high') 'Allow помечен как high'
    Test-Assert ($types -contains 'consent.changed') 'изменение разрешения обнаружено'
    Test-Assert ($types -contains 'consent.used') 'факт использования обнаружен'

    $prevBrowsers = [ordered]@{ 'Chrome|Default' = [ordered]@{ default = 3; exceptions = [ordered]@{} } }
    $currBrowsers = [ordered]@{ 'Chrome|Default' = [ordered]@{ default = 2; exceptions = [ordered]@{ 'https://site.test:443' = 1 } } }

    $browserEvents = @(Compare-BrowserState -Previous $prevBrowsers -Current $currBrowsers)
    $browserTypes = @($browserEvents | ForEach-Object { $_.type })

    Test-Assert ($browserTypes -contains 'browser.default.changed') 'смена режима браузера обнаружена'
    Test-Assert ($browserTypes -contains 'browser.exception.new') 'новое исключение для сайта обнаружено'

    $noise = @(Compare-ConsentState -Previous $prevConsent -Current $prevConsent)
    Test-Assert ($noise.Count -eq 0) 'нет событий, когда ничего не изменилось'

    Write-Host ''
    if ($script:SelfTestFailures -eq 0) {
        Write-Host 'Все проверки пройдены.' -ForegroundColor Green
        exit 0
    }
    Write-Host ('Провалено проверок: {0}' -f $script:SelfTestFailures) -ForegroundColor Red
    exit 1
}

# --------------------------------------------------------------------------
# Точка входа
# --------------------------------------------------------------------------

switch ($Mode) {
    'Audit'    { Invoke-Audit }
    'Snapshot' { Invoke-Snapshot }
    'Watch'    { Invoke-Watch }
    'Baseline' { Invoke-Baseline }
    'Diff'     { Invoke-Diff }
    'Report'   { Invoke-Report }
    'SelfTest' { Invoke-SelfTest }
}

