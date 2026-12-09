# LocationWatch.Core.ps1
# Общая логика: чтение состояния системы, аудит, оценка, сетевые сигналы.
# Файл только определяет функции - точка входа находится в LocationWatch.ps1 и LocationWatch.UI.ps1.

$script:ConsentUser    = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location'
$script:ConsentMachine = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location'
$script:PolicyKey      = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors'
$script:ChromeUserData = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'

$script:DefaultConfig = [ordered]@{
    intervalSec      = 3
    processKeywords  = @('claude', 'anthropic', 'chrome-native-host', 'codex', 'chatgpt', 'openai', 'copilot', 'cursor', 'gemini', 'perplexity')
    networkCheck     = $false
    watchChrome      = $true
    watchNativeHosts = $true
    watchProcesses   = $true
}

$script:ChromeCache = @{}

function Get-LocationWatchConfig {
    param([string]$ConfigPath)

    $config = [ordered]@{}
    foreach ($k in $script:DefaultConfig.Keys) { $config[$k] = $script:DefaultConfig[$k] }

    if ($ConfigPath -and (Test-Path -LiteralPath $ConfigPath)) {
        try {
            $loaded = Get-Content -LiteralPath $ConfigPath -Raw -Encoding utf8 | ConvertFrom-Json
            foreach ($p in $loaded.PSObject.Properties) { $config[$p.Name] = $p.Value }
        }
        catch { }
    }

    return $config
}

# --------------------------------------------------------------------------
# Базовые преобразования
# --------------------------------------------------------------------------

function ConvertFrom-FileTimeValue {
    param($Value)
    if ($null -eq $Value) { return $null }
    try {
        $n = [int64]$Value
        if ($n -le 0) { return $null }
        return [datetime]::FromFileTimeUtc($n).ToLocalTime()
    }
    catch { return $null }
}

function ConvertTo-IsoTime {
    param($Value)
    $dt = ConvertFrom-FileTimeValue $Value
    if ($null -eq $dt) { return $null }
    return $dt.ToString('o')
}

function ConvertTo-HashtableDeep {
    param($InputObject)

    if ($null -eq $InputObject) { return $null }

    if ($InputObject -is [System.Collections.IDictionary]) {
        $result = [ordered]@{}
        foreach ($k in @($InputObject.Keys)) { $result[[string]$k] = ConvertTo-HashtableDeep $InputObject[$k] }
        return $result
    }

    if ($InputObject -is [pscustomobject]) {
        $result = [ordered]@{}
        foreach ($p in $InputObject.PSObject.Properties) { $result[$p.Name] = ConvertTo-HashtableDeep $p.Value }
        return $result
    }

    if ($InputObject -is [datetime]) { return $InputObject.ToString('o') }

    return $InputObject
}

# --------------------------------------------------------------------------
# Windows: служба, переключатели, разрешения приложений
# --------------------------------------------------------------------------

function Get-LocationSwitch {
    $machine = Get-ItemPropertyValue -Path $script:ConsentMachine -Name 'Value' -ErrorAction SilentlyContinue
    $user    = Get-ItemPropertyValue -Path $script:ConsentUser    -Name 'Value' -ErrorAction SilentlyContinue
    $policy  = Get-ItemPropertyValue -Path $script:PolicyKey      -Name 'DisableLocation' -ErrorAction SilentlyContinue

    [ordered]@{
        machineAllow    = $machine
        userAllow       = $user
        disableByPolicy = $policy
    }
}

function Get-LocationServiceState {
    $svc = Get-Service -Name 'lfsvc' -ErrorAction SilentlyContinue

    $cfgStatus = $null
    try {
        $cfgStatus = Get-ItemPropertyValue -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\lfsvc\Service\Configuration' -Name 'Status' -ErrorAction Stop
    }
    catch { }

    [ordered]@{
        status       = if ($svc) { [string]$svc.Status } else { 'missing' }
        startType    = if ($svc) { [string]$svc.StartType } else { 'missing' }
        configStatus = $cfgStatus
    }
}

function Get-ConsentStoreState {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$Scope
    )

    $result = [ordered]@{}
    if (-not (Test-Path -LiteralPath $Root)) { return $result }

    $npGlobal = $null
    $npPath = Join-Path $Root 'NonPackaged'
    if (Test-Path -LiteralPath $npPath) {
        try { $npGlobal = Get-ItemPropertyValue -LiteralPath $npPath -Name 'Value' -ErrorAction Stop } catch { }
        if (-not $npGlobal) {
            try { $npGlobal = Get-ItemPropertyValue -LiteralPath $Root -Name 'Value' -ErrorAction Stop } catch { }
        }
    }

    foreach ($child in (Get-ChildItem -LiteralPath $Root -ErrorAction SilentlyContinue)) {
        if ($child.PSChildName -eq 'NonPackaged') {
            foreach ($np in (Get-ChildItem -LiteralPath $child.PSPath -ErrorAction SilentlyContinue)) {
                if ($np.PSChildName -eq 'Executables') { continue }
                $name = $np.PSChildName -replace '#', '\'
                $props = Get-ItemProperty -LiteralPath $np.PSPath -ErrorAction SilentlyContinue

                $raw = $props.Value
                $hasOwn = ($null -ne $raw -and "$raw" -ne '')
                $effective = if ($hasOwn) { $raw } elseif ($npGlobal) { $npGlobal } else { 'Prompt' }

                $result["NonPackaged|$name"] = [ordered]@{
                    value    = $effective
                    explicit = $hasOwn
                    start    = (ConvertTo-IsoTime $props.LastUsedTimeStart)
                    stop     = (ConvertTo-IsoTime $props.LastUsedTimeStop)
                }
            }
            continue
        }

        $props = Get-ItemProperty -LiteralPath $child.PSPath -ErrorAction SilentlyContinue
        $raw = $props.Value
        $hasOwn = ($null -ne $raw -and "$raw" -ne '')
        $result["$Scope|$($child.PSChildName)"] = [ordered]@{
            value    = $(if ($hasOwn) { $raw } else { 'Prompt' })
            explicit = $hasOwn
            start    = (ConvertTo-IsoTime $props.LastUsedTimeStart)
            stop     = (ConvertTo-IsoTime $props.LastUsedTimeStop)
        }
    }

    return $result
}

function Get-ConsentSnapshot {
    $all = [ordered]@{}
    $machine = Get-ConsentStoreState -Root $script:ConsentMachine -Scope 'Machine'
    $user    = Get-ConsentStoreState -Root $script:ConsentUser    -Scope 'User'

    foreach ($k in $machine.Keys) { $all[$k] = $machine[$k] }
    foreach ($k in $user.Keys)    { $all[$k] = $user[$k] }

    return $all
}

function Get-RegionSignals {
    $tz      = Get-TimeZone
    $intl    = Get-ItemProperty -Path 'HKCU:\Control Panel\International' -ErrorAction SilentlyContinue
    $geo     = Get-ItemProperty -Path 'HKCU:\Control Panel\International\Geo' -ErrorAction SilentlyContinue
    $preload = Get-ItemProperty -Path 'HKCU:\Keyboard Layout\Preload' -ErrorAction SilentlyContinue

    $keyboards = @()
    if ($preload) {
        foreach ($p in $preload.PSObject.Properties) {
            if ($p.Name -match '^\d+$') { $keyboards += [string]$p.Value }
        }
    }

    [ordered]@{
        timeZone   = $tz.Id
        utcOffset  = ('{0}{1}' -f $(if ($tz.BaseUtcOffset.TotalHours -ge 0) { '+' } else { '-' }), $tz.BaseUtcOffset.ToString('hh\:mm'))
        locale     = $intl.LocaleName
        nationCode = $geo.Nation
        nationIso  = $geo.Name
        keyboards  = ($keyboards -join ',')
        uiCulture  = (Get-UICulture).Name
    }
}

# --------------------------------------------------------------------------
# Браузеры на Chromium
# --------------------------------------------------------------------------

function Get-BrowserInstallations {
    $roots = [ordered]@{
        'Chrome'   = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'
        'Edge'     = Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\User Data'
        'Brave'    = Join-Path $env:LOCALAPPDATA 'BraveSoftware\Brave-Browser\User Data'
        'Vivaldi'  = Join-Path $env:LOCALAPPDATA 'Vivaldi\User Data'
        'Yandex'   = Join-Path $env:LOCALAPPDATA 'Yandex\YandexBrowser\User Data'
        'Chromium' = Join-Path $env:LOCALAPPDATA 'Chromium\User Data'
    }

    $found = @()
    foreach ($name in $roots.Keys) {
        $path = $roots[$name]
        if (Test-Path -LiteralPath $path) {
            $found += [pscustomobject]@{ Name = $name; Path = $path }
        }
    }
    return $found
}

function Get-BrowserProfiles {
    param([Parameter(Mandatory)]$Browser)

    $profiles = Get-ChildItem -LiteralPath $Browser.Path -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -eq 'Default' -or $_.Name -like 'Profile *' }

    foreach ($p in $profiles) {
        $pref = Join-Path $p.FullName 'Preferences'
        if (Test-Path -LiteralPath $pref) {
            [pscustomobject]@{ Browser = $Browser.Name; Profile = $p.Name; Path = $p.FullName; PrefPath = $pref }
        }
    }
}

function Get-BrowserGeoSettings {
    param([switch]$UseCache)

    $result = [ordered]@{}

    foreach ($browser in (Get-BrowserInstallations)) {
        foreach ($profile in (Get-BrowserProfiles -Browser $browser)) {
            $key = '{0}|{1}' -f $profile.Browser, $profile.Profile
            $mtime = (Get-Item -LiteralPath $profile.PrefPath).LastWriteTimeUtc

            if ($UseCache -and $script:ChromeCache.ContainsKey($key)) {
                $cached = $script:ChromeCache[$key]
                if ($cached.mtime -eq $mtime) {
                    $result[$key] = $cached.state
                    continue
                }
            }

            try {
                $prefs = Get-Content -LiteralPath $profile.PrefPath -Raw -Encoding utf8 | ConvertFrom-Json
            }
            catch { continue }

            $exceptions = [ordered]@{}
            $gex = $prefs.profile.content_settings.exceptions.geolocation
            if ($gex) {
                foreach ($o in $gex.PSObject.Properties) { $exceptions[$o.Name] = $o.Value.setting }
            }

            $state = [ordered]@{
                browser    = $profile.Browser
                profile    = $profile.Profile
                default    = $prefs.profile.default_content_setting_values.geolocation
                exceptions = $exceptions
            }

            $script:ChromeCache[$key] = @{ mtime = $mtime; state = $state }
            $result[$key] = $state
        }
    }

    return $result
}

function Resolve-ExtensionName {
    param([string]$Name, [string]$ExtensionDir, [string]$DefaultLocale)

    if (-not $Name -or $Name -notmatch '^__MSG_(.+)__$') { return $Name }

    $key = $Matches[1]
    $locales = @()
    if ($DefaultLocale) {
        $locales += $DefaultLocale
        $locales += ($DefaultLocale -replace '_', '-')
    }
    $locales += @('en', 'en_US', 'ru')

    foreach ($locale in $locales) {
        $messagesFile = Join-Path $ExtensionDir (Join-Path '_locales' (Join-Path $locale 'messages.json'))
        if (-not (Test-Path -LiteralPath $messagesFile)) { continue }
        try {
            $messages = Get-Content -LiteralPath $messagesFile -Raw -Encoding utf8 | ConvertFrom-Json
            $entry = $messages.$key
            if ($entry -and $entry.message) { return [string]$entry.message }
        }
        catch { }
    }

    return $key
}

function Get-BrowserExtensions {
    $items = @()

    foreach ($browser in (Get-BrowserInstallations)) {
        foreach ($profile in (Get-BrowserProfiles -Browser $browser)) {
            $extRoot = Join-Path $profile.Path 'Extensions'
            if (-not (Test-Path -LiteralPath $extRoot)) { continue }

            foreach ($extDir in (Get-ChildItem -LiteralPath $extRoot -Directory -ErrorAction SilentlyContinue)) {
                $manifestFile = $null
                $candidate = Get-ChildItem -LiteralPath $extDir.FullName -Directory -ErrorAction SilentlyContinue |
                    Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'manifest.json' } |
                    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

                if ($candidate) { $manifestFile = Get-Item -LiteralPath $candidate }
                else {
                    $manifestFile = Get-ChildItem -LiteralPath $extDir.FullName -Recurse -Filter 'manifest.json' -ErrorAction SilentlyContinue |
                        Select-Object -First 1
                }
                if (-not $manifestFile) { continue }

                try { $m = Get-Content -LiteralPath $manifestFile.FullName -Raw -Encoding utf8 | ConvertFrom-Json }
                catch { continue }

                $displayName = Resolve-ExtensionName -Name $m.name -ExtensionDir $manifestFile.DirectoryName -DefaultLocale $m.default_locale
                $perms = @($m.permissions)
                $hostPerms = @($m.host_permissions)

                $allUrlsContent = $false
                foreach ($cs in @($m.content_scripts)) {
                    if ($cs.matches -contains '<all_urls>') { $allUrlsContent = $true }
                }

                $items += [pscustomobject]@{
                    browser         = $browser.Name
                    profile         = $profile.Profile
                    id              = $extDir.Name
                    name            = $displayName
                    version         = $m.version
                    allUrls         = (($hostPerms -contains '<all_urls>') -or $allUrlsContent)
                    canDebug        = ($perms -contains 'debugger')
                    nativeMessaging = ($perms -contains 'nativeMessaging')
                    tabsOrHistory   = (($perms -contains 'tabs') -or ($perms -contains 'webNavigation') -or ($perms -contains 'history'))
                }
            }
        }
    }

    return $items
}

function Get-NativeHosts {
    $result = [ordered]@{}
    $roots = @(
        'HKCU:\Software\Google\Chrome\NativeMessagingHosts',
        'HKLM:\Software\Google\Chrome\NativeMessagingHosts',
        'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts',
        'HKLM:\Software\Microsoft\Edge\NativeMessagingHosts'
    )

    foreach ($root in $roots) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($key in (Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            $manifest = Get-ItemPropertyValue -LiteralPath $key.PSPath -Name '(default)' -ErrorAction SilentlyContinue
            $result[$key.PSChildName] = $manifest
        }
    }

    return $result
}

# --------------------------------------------------------------------------
# Процессы
# --------------------------------------------------------------------------

function Get-WatchedProcesses {
    param($Config)

    $result = [ordered]@{}
    if (-not $Config) { $Config = $script:DefaultConfig }
    if (-not $Config.watchProcesses) { return $result }

    $keywords = @($Config.processKeywords) | Where-Object { $_ } | ForEach-Object { ([string]$_).ToLowerInvariant() }

    foreach ($proc in (Get-Process -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $proc.Path } catch { }
        $haystack = ('{0} {1}' -f $proc.ProcessName, $path).ToLowerInvariant()

        foreach ($kw in $keywords) {
            if ($haystack.Contains($kw)) {
                $result[[string]$proc.Id] = [ordered]@{ pid = [int]$proc.Id; name = $proc.ProcessName; path = $path }
                break
            }
        }
    }

    return $result
}

function Get-ProcessDetails {
    param($Config)

    $watch = Get-WatchedProcesses -Config $Config
    $details = @()

    foreach ($entry in $watch.Values) {
        $cim = $null
        try { $cim = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $($entry.pid)" -ErrorAction SilentlyContinue } catch { }

        $details += [pscustomobject]@{
            pid      = $entry.pid
            process  = $entry.name
            path     = $entry.path
            command  = if ($cim) { $cim.CommandLine } else { $null }
            parentId = if ($cim) { $cim.ParentProcessId } else { $null }
        }
    }

    return $details
}

# --------------------------------------------------------------------------
# Сеть: VPN, прокси, DNS, внешний IP
# --------------------------------------------------------------------------

function Get-NetworkSignals {
    param([bool]$CheckEgress = $false)

    $vpnPattern = 'vpn|wireguard|openvpn|tap-|tun|wintun|tailscale|zerotier|cloudflare warp|nord|expressvpn|proton|surfshark|outline|shadowsocks|sing-box|v2ray|xray|amnezia|wireguard'

    $adapters = @(Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' })
    $vpnAdapters = @($adapters | Where-Object {
        ($_.InterfaceDescription -match $vpnPattern) -or ($_.Name -match $vpnPattern)
    })

    $defaultRoutes = @(Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue)
    $defaultRoute = $defaultRoutes | Sort-Object { $_.RouteMetric }, ifIndex | Select-Object -First 1
    $defaultAdapter = $null
    if ($defaultRoute) {
        $defaultAdapter = $adapters | Where-Object { $_.ifIndex -eq $defaultRoute.ifIndex } | Select-Object -First 1
    }

    $vpnActive = $false
    if ($defaultAdapter -and $vpnAdapters.Count -gt 0) {
        foreach ($v in $vpnAdapters) {
            if ($v.ifIndex -eq $defaultAdapter.ifIndex) { $vpnActive = $true; break }
        }
    }

    $proxy = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
    $proxyEnabled = ($proxy.ProxyEnable -eq 1)

    $dns = @()
    foreach ($d in (Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue)) {
        if (-not $d.ServerAddresses) { continue }
        foreach ($s in $d.ServerAddresses) {
            $dns += [pscustomobject]@{ Interface = $d.InterfaceAlias; Server = $s }
        }
    }

    $dnsLeak = $false
    if ($vpnActive -and $defaultAdapter) {
        $foreign = @($dns | Where-Object { $_.Interface -ne $defaultAdapter.Name })
        $dnsLeak = ($foreign.Count -gt 0)
    }

    $egress = $null
    if ($CheckEgress) {
        foreach ($uri in @('https://ipinfo.io/json', 'https://ifconfig.co/json')) {
            try {
                $egress = Invoke-RestMethod -Uri $uri -TimeoutSec 8 -Headers @{ 'User-Agent' = 'LocationWatch/1.0' }
                break
            }
            catch { $egress = $null }
        }
    }

    [ordered]@{
        vpnActive      = $vpnActive
        vpnAdapters    = @($vpnAdapters | ForEach-Object { $_.Name })
        defaultAdapter = if ($defaultAdapter) { $defaultAdapter.Name } else { $null }
        proxyEnabled   = $proxyEnabled
        proxyServer    = if ($proxyEnabled) { $proxy.ProxyServer } else { $null }
        dns            = $dns
        dnsLeak        = $dnsLeak
        egress         = $egress
        egressChecked  = $CheckEgress
    }
}

# --------------------------------------------------------------------------
# Аудит: находки и светофор
# --------------------------------------------------------------------------

function New-Finding {
    param(
        [string]$Id,
        [ValidateSet('critical', 'warning', 'info')][string]$Severity,
        [string]$Category,
        [string]$Title,
        [string]$Detail,
        [string]$Fix
    )

    [pscustomobject]@{
        id       = $Id
        severity = $Severity
        category = $Category
        title    = $Title
        detail   = $Detail
        fix      = $Fix
    }
}

function Get-GeoModeName {
    param($Value)
    if ($null -eq $Value -or "$Value" -eq '') { return 'не задан (спрашивать)' }
    switch ([int]$Value) {
        1 { 'разрешено' }
        2 { 'заблокировано' }
        3 { 'спрашивать' }
        default { [string]$Value }
    }
}

# У каждого браузера своя схема внутренних страниц
function Get-BrowserGeoSettingsPath {
    param([string]$Browser)

    switch ($Browser) {
        'Edge'    { 'edge://settings/content/location' }
        'Brave'   { 'brave://settings/content/location' }
        'Yandex'  { 'Настройки → Сайты → Расширенные настройки сайтов → Доступ к местоположению' }
        'Vivaldi' { 'Настройки → Приватность → Разрешения сайтов → Местоположение' }
        default   { 'chrome://settings/content/location' }
    }
}

function Get-BrowserGeoFixAction {
    param([string]$Browser)

    $path = Get-BrowserGeoSettingsPath -Browser $Browser

    if ($Browser -in @('Yandex', 'Vivaldi')) {
        return "$path → «Заблокировать»"
    }

    return "$path → «Не разрешать сайтам видеть ваше местоположение»"
}

function Get-BrowserExtensionsUrl {
    param([string]$Browser)

    switch ($Browser) {
        'Edge'    { 'edge://extensions' }
        'Brave'   { 'brave://extensions' }
        'Yandex'  { 'browser://extensions' }
        'Vivaldi' { 'vivaldi://extensions' }
        default   { 'chrome://extensions' }
    }
}

function Invoke-LocationAudit {
    param(
        $Config,
        [bool]$NetworkCheck = $false,
        [scriptblock]$Progress
    )

    if (-not $Config) { $Config = $script:DefaultConfig }
    $findings = New-Object System.Collections.ArrayList

    function Report-Progress {
        param([int]$Percent, [string]$Message)
        if ($Progress) { & $Progress $Percent $Message }
    }

    # --- 1. Windows ---
    Report-Progress 5 'Проверяю службу определения местоположения...'
    $service = Get-LocationServiceState
    $switchState = Get-LocationSwitch

    Report-Progress 15 'Читаю разрешения приложений...'
    $consent = Get-ConsentSnapshot

    $policyDisabled = ($switchState.disableByPolicy -eq 1)
    $switchAllow = ($switchState.machineAllow -eq 'Allow') -or ($switchState.userAllow -eq 'Allow')

    if ($service.status -eq 'Running' -and $switchAllow -and -not $policyDisabled) {
        [void]$findings.Add((New-Finding -Id 'win.service' -Severity 'critical' -Category 'windows' `
            -Title 'Служба геолокации Windows включена' `
            -Detail ("Служба lfsvc запущена, общий доступ: machine={0}, user={1}. Любое приложение может запросить координаты через Wi-Fi-триангуляцию." -f $switchState.machineAllow, $switchState.userAllow) `
            -Fix 'Параметры → Конфиденциальность и защита → Местоположение → выключить «Службы определения местоположения». Либо политика DisableLocation=1.'))
    }
    elseif (-not $policyDisabled) {
        [void]$findings.Add((New-Finding -Id 'win.policy' -Severity 'info' -Category 'windows' `
            -Title 'Нет политики DisableLocation' `
            -Detail 'Служба сейчас не активна, но её может включить любое приложение или обновление Windows.' `
            -Fix 'HKLM\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors → DisableLocation = 1 (нужен администратор).'))
    }

    $allowApps = @($consent.Keys | Where-Object {
        $consent[$_].value -eq 'Allow' -and $consent[$_].explicit -and $_ -like 'User|*'
    })
    if ($allowApps.Count -gt 0) {
        $names = @($allowApps | ForEach-Object { ($_ -split '\|', 2)[1] })
        [void]$findings.Add((New-Finding -Id 'win.apps' -Severity 'warning' -Category 'windows' `
            -Title ("Постоянный доступ к геолокации у {0} приложений" -f $allowApps.Count) `
            -Detail ('Приложения с разрешением Allow: ' + (($names | Select-Object -First 12) -join ', ')) `
            -Fix 'Параметры → Конфиденциальность → Местоположение → отключить доступ для ненужных приложений.'))
    }

    # --- 2. Браузеры ---
    Report-Progress 35 'Читаю настройки браузеров...'
    $browsers = Get-BrowserGeoSettings
    $browserCount = 0

    foreach ($key in $browsers.Keys) {
        $state = $browsers[$key]
        $browserCount++

        $mode = [int]($state.default)
        if ($state.default -ne $null -and $mode -eq 1) {
            [void]$findings.Add((New-Finding -Id "browser.allow.$key" -Severity 'critical' -Category 'browser' `
                -Title ("{0} / {1}: геолокация разрешена сайтам" -f $state.browser, $state.profile) `
                -Detail 'Режим по умолчанию — «разрешено»: сайты получают координаты без запроса.' `
                -Fix ("Открыть {0}, профиль {1}: {2}." -f $state.browser, $state.profile, (Get-BrowserGeoFixAction -Browser $state.browser))))
        }
        elseif ($state.default -eq $null -or $mode -eq 3) {
            [void]$findings.Add((New-Finding -Id "browser.ask.$key" -Severity 'warning' -Category 'browser' `
                -Title ("{0} / {1}: режим «спрашивать»" -f $state.browser, $state.profile) `
                -Detail 'Сайт может запросить координаты и получить их одним нажатием «Разрешить».' `
                -Fix (Get-BrowserGeoFixAction -Browser $state.browser)))
        }

        foreach ($origin in $state.exceptions.Keys) {
            if ([int]$state.exceptions[$origin] -eq 1) {
                [void]$findings.Add((New-Finding -Id "browser.site.$key.$origin" -Severity 'warning' -Category 'browser' `
                    -Title ("{0} / {1}: сайт {2} имеет доступ" -f $state.browser, $state.profile, $origin) `
                    -Detail 'Постоянное разрешение для конкретного сайта перекрывает общую блокировку.' `
                    -Fix ("Убрать сайт из списка «Разрешено»: {0}." -f (Get-BrowserGeoSettingsPath -Browser $state.browser))))
            }
        }
    }

    if ($browserCount -eq 0) {
        [void]$findings.Add((New-Finding -Id 'browser.none' -Severity 'info' -Category 'browser' `
            -Title 'Браузеры на Chromium не найдены' `
            -Detail 'Проверены Chrome, Edge, Brave, Vivaldi, Yandex, Chromium.' `
            -Fix 'Ничего делать не нужно.'))
    }

    # --- 3. Расширения и native-хосты ---
    Report-Progress 55 'Проверяю расширения и native-хосты...'
    $extensions = @(Get-BrowserExtensions)
    $nativeHosts = Get-NativeHosts

    $risky = @($extensions | Where-Object { $_.allUrls -and $_.canDebug })
    foreach ($ext in $risky) {
        $level = if ($ext.nativeMessaging) { 'warning' } else { 'info' }
        $extra = if ($ext.nativeMessaging) { ' и запускать локальные процессы (nativeMessaging)' } else { '' }
        [void]$findings.Add((New-Finding -Id ("ext.{0}.{1}.{2}" -f $ext.browser, $ext.profile, $ext.id) -Severity $level -Category 'extensions' `
            -Title ("{0}: расширение «{1}» читает любые страницы" -f $ext.browser, $ext.name) `
            -Detail ("Доступ к <all_urls>, отладчик вкладок{0}. Профиль {1}, версия {2}." -f $extra, $ext.profile, $ext.version) `
            -Fix ("{0} → «Доступ к сайтам» → «По щелчку»; отключить расширение там, где оно не нужно." -f (Get-BrowserExtensionsUrl -Browser $ext.browser))))
    }

    if ($nativeHosts.Count -gt 0) {
        [void]$findings.Add((New-Finding -Id 'native.hosts' -Severity 'info' -Category 'extensions' `
            -Title ("Зарегистрировано native-хостов: {0}" -f $nativeHosts.Count) `
            -Detail (($nativeHosts.Keys | Select-Object -First 10) -join ', ') `
            -Fix 'Проверить список: реестр HKCU\Software\Google\Chrome\NativeMessagingHosts. Лишние — удалить.'))
    }

    # --- 4. Сеть ---
    Report-Progress 75 'Проверяю сетевые сигналы...'
    $network = Get-NetworkSignals -CheckEgress:$NetworkCheck
    $region = Get-RegionSignals

    if ($network.proxyEnabled) {
        [void]$findings.Add((New-Finding -Id 'net.proxy' -Severity 'warning' -Category 'network' `
            -Title 'Настроен системный прокси' `
            -Detail ("Прокси {0}. Весь трафик, включая запросы приложений, идёт через него." -f $network.proxyServer) `
            -Fix 'Параметры → Сеть и Интернет → Прокси → отключить, если не используется осознанно.'))
    }

    if ($network.vpnActive) {
        [void]$findings.Add((New-Finding -Id 'net.vpn' -Severity 'info' -Category 'network' `
            -Title 'Трафик идёт через VPN' `
            -Detail ("Активен интерфейс: {0}. Сетевые методы определения местоположения (IP) покажут чужой регион — данные о вас менее достоверны, но сам факт VPN заметен." -f ($network.vpnAdapters -join ', ')) `
            -Fix 'Действий не требуется; учитывайте, что часть сервисов блокирует VPN.'))
    }

    if ($network.dnsLeak) {
        [void]$findings.Add((New-Finding -Id 'net.dns' -Severity 'warning' -Category 'network' `
            -Title 'Возможен DNS-leak' `
            -Detail 'VPN активен, но DNS-серверы принадлежат другому интерфейсу — запросы могут уходить мимо туннеля.' `
            -Fix 'Включить DNS в настройках VPN либо задать DNS вручную на VPN-адаптере.'))
    }

    if ($NetworkCheck) {
        if ($network.egress) {
            $egress = $network.egress
            $egressCountry = [string]$egress.country
            $mismatch = ($egressCountry -and $region.nationIso -and $egressCountry -ne $region.nationIso)

            if ($mismatch) {
                [void]$findings.Add((New-Finding -Id 'net.egress.mismatch' -Severity 'info' -Category 'network' `
                    -Title ("Внешний IP в стране {0}, система в {1}" -f $egressCountry, $region.nationIso) `
                    -Detail ("IP {0}, {1}, {2}. Расхождение — признак VPN/прокси: приложения не смогут определить ваше реальное местоположение по сети." -f $egress.ip, $egress.city, $egress.org) `
                    -Fix 'Ничего делать не нужно, если маскировка — цель.'))
            }
            elseif ($egress.city) {
                [void]$findings.Add((New-Finding -Id 'net.egress.visible' -Severity 'warning' -Category 'network' `
                    -Title ("IP определяет город: {0}" -f $egress.city) `
                    -Detail ("Провайдер {0}, IP {1}. Любой сайт видит этот город без всяких разрешений." -f $egress.org, $egress.ip) `
                    -Fix 'Скрыть можно только VPN или прокси.'))
            }
        }
        else {
            [void]$findings.Add((New-Finding -Id 'net.egress.failed' -Severity 'info' -Category 'network' `
                -Title 'Не удалось проверить внешний IP' `
                -Detail 'Запрос к ipinfo.io / ifconfig.co не выполнен (нет сети или блокировка).' `
                -Fix 'Проверить подключение к интернету.'))
        }
    }

    # --- 5. Контекст ---
    Report-Progress 90 'Собираю итог...'
    [void]$findings.Add((New-Finding -Id 'ctx.region' -Severity 'info' -Category 'context' `
        -Title ("Регион определяется без разрешений: {0}, UTC{1}" -f $region.nationIso, $region.utcOffset) `
        -Detail ("Часовой пояс {0}, локаль {1}, раскладки {2}. Эти данные доступны любой программе без запроса." -f $region.timeZone, $region.locale, $region.keyboards) `
        -Fix 'Изменить можно только сменой часового пояса и локали в системе.'))

    $runningWatched = @(Get-ProcessDetails -Config $Config).Count
    [void]$findings.Add((New-Finding -Id 'ctx.processes' -Severity 'info' -Category 'context' `
        -Title ("Наблюдаемые процессы: {0}" -f $runningWatched) `
        -Detail 'Приложения из списка наблюдения, запущенные сейчас.' `
        -Fix 'Список настраивается в locationwatch.config.json.'))

    Report-Progress 100 'Готово'

    $critical = @($findings | Where-Object severity -eq 'critical')
    $warning = @($findings | Where-Object severity -eq 'warning')
    $info = @($findings | Where-Object severity -eq 'info')

    $verdict = if ($critical.Count -gt 0) { 'red' } elseif ($warning.Count -gt 0) { 'yellow' } else { 'green' }

    [ordered]@{
        generatedAt = (Get-Date).ToString('o')
        computer    = $env:COMPUTERNAME
        verdict     = $verdict
        counts      = [ordered]@{ critical = $critical.Count; warning = $warning.Count; info = $info.Count }
        findings    = @($findings)
        signals     = [ordered]@{
            windows = [ordered]@{
                service         = $service
                switch          = $switchState
                policyDisabled  = $policyDisabled
                consentEntries  = $consent.Count
            }
            region  = $region
            network = $network
            counts  = [ordered]@{
                browsers   = $browserCount
                extensions = $extensions.Count
                nativeHosts = $nativeHosts.Count
            }
        }
    }
}

# --------------------------------------------------------------------------
# Снимок и сравнение (для CLI: snapshot / diff / watch)
# --------------------------------------------------------------------------

function Get-FullSnapshot {
    param($Config)

    if (-not $Config) { $Config = $script:DefaultConfig }

    [ordered]@{
        generatedAt = (Get-Date).ToString('o')
        computer    = $env:COMPUTERNAME
        user        = $env:USERNAME
        switch      = Get-LocationSwitch
        service     = Get-LocationServiceState
        region      = Get-RegionSignals
        consent     = Get-ConsentSnapshot
        browsers    = Get-BrowserGeoSettings
        nativeHosts = Get-NativeHosts
        extensions  = @(Get-BrowserExtensions)
        processes   = @(Get-ProcessDetails -Config $Config)
    }
}

function Compare-ConsentState {
    param($Previous, $Current)

    $events = @()

    foreach ($key in $Current.Keys) {
        if (-not $Previous.Contains($key)) {
            $item = $Current[$key]
            $severity = if ($item.value -eq 'Allow') { 'high' } else { 'medium' }
            $events += [pscustomobject]@{
                type = 'consent.new'; severity = $severity
                message = "Новая запись доступа к геолокации: $key -> $($item.value)"
                data = @{ key = $key; value = $item.value }
            }
            continue
        }

        $old = $Previous[$key]
        $new = $Current[$key]

        if ([string]$old.value -ne [string]$new.value) {
            $severity = if ($new.value -eq 'Allow') { 'high' } else { 'medium' }
            $events += [pscustomobject]@{
                type = 'consent.changed'; severity = $severity
                message = "Изменено разрешение: $key : $($old.value) -> $($new.value)"
                data = @{ key = $key; from = $old.value; to = $new.value }
            }
        }

        if ([string]$old.start -ne [string]$new.start -and $new.start) {
            $when = try { ([datetime]::Parse([string]$new.start)).ToString('HH:mm:ss') } catch { [string]$new.start }
            $events += [pscustomobject]@{
                type = 'consent.used'; severity = 'high'
                message = "Использование геолокации: $key в $when"
                data = @{ key = $key; start = [string]$new.start }
            }
        }
    }

    foreach ($key in $Previous.Keys) {
        if (-not $Current.Contains($key)) {
            $events += [pscustomobject]@{
                type = 'consent.removed'; severity = 'medium'
                message = "Запись доступа исчезла: $key"
                data = @{ key = $key }
            }
        }
    }

    return $events
}

function Compare-BrowserState {
    param($Previous, $Current)

    $events = @()

    foreach ($key in $Current.Keys) {
        if (-not $Previous.Contains($key)) {
            $events += [pscustomobject]@{
                type = 'browser.profile.new'; severity = 'low'
                message = "Новый профиль браузера: $key"
                data = @{ key = $key }
            }
            continue
        }

        $old = $Previous[$key]
        $new = $Current[$key]

        if ([string]$old.default -ne [string]$new.default) {
            $events += [pscustomobject]@{
                type = 'browser.default.changed'; severity = 'medium'
                message = "Браузер/$key : режим геолокации $(Get-GeoModeName $old.default) -> $(Get-GeoModeName $new.default)"
                data = @{ key = $key; from = $old.default; to = $new.default }
            }
        }

        foreach ($origin in $new.exceptions.Keys) {
            if (-not $old.exceptions.Contains($origin)) {
                $severity = if ([int]$new.exceptions[$origin] -eq 1) { 'high' } else { 'low' }
                $events += [pscustomobject]@{
                    type = 'browser.exception.new'; severity = $severity
                    message = "Браузер/$key : сайту $origin выдано разрешение"
                    data = @{ key = $key; origin = $origin }
                }
                continue
            }

            if ([string]$old.exceptions[$origin] -ne [string]$new.exceptions[$origin]) {
                $events += [pscustomobject]@{
                    type = 'browser.exception.changed'; severity = 'medium'
                    message = "Браузер/$key : изменено разрешение для $origin"
                    data = @{ key = $key; origin = $origin }
                }
            }
        }

        foreach ($origin in $old.exceptions.Keys) {
            if (-not $new.exceptions.Contains($origin)) {
                $events += [pscustomobject]@{
                    type = 'browser.exception.removed'; severity = 'low'
                    message = "Браузер/$key : разрешение для $origin удалено"
                    data = @{ key = $key; origin = $origin }
                }
            }
        }
    }

    foreach ($key in $Previous.Keys) {
        if (-not $Current.Contains($key)) {
            $events += [pscustomobject]@{
                type = 'browser.profile.removed'; severity = 'low'
                message = "Профиль браузера исчез: $key"
                data = @{ key = $key }
            }
        }
    }

    return $events
}

