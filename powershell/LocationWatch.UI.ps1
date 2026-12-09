#Requires -Version 5.1
<#
.SYNOPSIS
    LocationWatch - оконный интерфейс со светофором и иконкой в трее.

.DESCRIPTION
    Запускать через Run-LocationWatch.cmd либо:
        pwsh -STA -File .\LocationWatch.UI.ps1

    Аудит выполняется в отдельном runspace, поэтому окно не подвисает,
    а прогресс виден и в окне, и в иконке трея.

.PARAMETER AutoScan
    Начать сканирование сразу после запуска.

.PARAMETER Minized
    Стартовать свёрнутым в трей (для автозапуска).

.PARAMETER ScreenshotPath
    Диагностика: сохранить снимок окна после сканирования и закрыться.

.PARAMETER AutoCloseSec
    Диагностика: закрыться через N секунд.
#>
param(
    [switch]$AutoScan,
    [switch]$Minimized,
    [int]$AutoCloseSec = 0,
    [string]$ScreenshotPath,
    [string]$DumpIcons,
    [string]$ConfigPath = ''
)

$ErrorActionPreference = 'Continue'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

Add-Type -Namespace LW -Name Native -MemberDefinition @'
[DllImport("user32.dll", SetLastError = true)]
public static extern bool DestroyIcon(IntPtr handle);
'@ -ErrorAction SilentlyContinue

. (Join-Path $PSScriptRoot 'LocationWatch.Core.ps1')

if (-not $ConfigPath) { $ConfigPath = Join-Path $PSScriptRoot 'locationwatch.config.json' }

$Config = Get-LocationWatchConfig -ConfigPath $ConfigPath
$script:OutDir = Join-Path $PSScriptRoot 'out'
if (-not (Test-Path -LiteralPath $script:OutDir)) { New-Item -ItemType Directory -Path $script:OutDir -Force | Out-Null }

function Write-UiError {
    param([string]$Where, $ErrorRecord)
    try {
        $msg = if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) { $ErrorRecord.Exception.Message } else { [string]$ErrorRecord }
        Add-Content -LiteralPath (Join-Path $script:OutDir 'ui-errors.log') -Value ('{0} [{1}] {2}' -f (Get-Date -Format 'HH:mm:ss'), $Where, $msg)
    }
    catch { }
}

# --------------------------------------------------------------------------
# Палитра и шрифты
# --------------------------------------------------------------------------

$ColorBg      = [System.Drawing.Color]::FromArgb(22, 24, 29)
$ColorPanel   = [System.Drawing.Color]::FromArgb(28, 31, 39)
$ColorPanel2  = [System.Drawing.Color]::FromArgb(18, 20, 26)
$ColorBorder  = [System.Drawing.Color]::FromArgb(44, 49, 60)
$ColorText    = [System.Drawing.Color]::FromArgb(230, 234, 242)
$ColorMuted   = [System.Drawing.Color]::FromArgb(138, 147, 166)
$ColorAccent  = [System.Drawing.Color]::FromArgb(76, 141, 255)
$ColorGreen   = [System.Drawing.Color]::FromArgb(53, 199, 119)
$ColorYellow  = [System.Drawing.Color]::FromArgb(232, 179, 58)
$ColorRed     = [System.Drawing.Color]::FromArgb(229, 84, 75)
$ColorGray    = [System.Drawing.Color]::FromArgb(58, 65, 80)
$ColorDim     = [System.Drawing.Color]::FromArgb(40, 45, 56)

$FontBase     = New-Object System.Drawing.Font('Segoe UI', 9.5)
$FontSmall    = New-Object System.Drawing.Font('Segoe UI', 8.5)
$FontVerdict  = New-Object System.Drawing.Font('Segoe UI Semibold', 24, [System.Drawing.FontStyle]::Bold)
$FontHeadline = New-Object System.Drawing.Font('Segoe UI Semibold', 12, [System.Drawing.FontStyle]::Bold)
$FontMono     = New-Object System.Drawing.Font('Consolas', 9)

$script:Verdict = 'gray'      # gray | green | yellow | red
$script:Scanning = $false
$script:ProgressValue = 0
$script:ProgressText = 'Готов к сканированию'
$script:LastResult = $null
$script:ScanSync = $null
$script:ScanPowerShell = $null
$script:ScanHandle = $null
$script:ScreenshotTaken = $false
$script:StartedAt = Get-Date
$script:LastTrayPercent = -1
$script:ArcIcon = $null

# --------------------------------------------------------------------------
# Иконки трея
# --------------------------------------------------------------------------

$script:IconCache = @{}

function Get-VerdictColor {
    param([string]$Verdict)
    switch ($Verdict) {
        'green'  { $ColorGreen }
        'yellow' { $ColorYellow }
        'red'    { $ColorRed }
        default  { $ColorGray }
    }
}

function New-TrafficIcon {
    param(
        [string]$Verdict = 'gray',
        [double]$Progress = -1
    )

    $bmp = New-Object System.Drawing.Bitmap(32, 32)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $color = Get-VerdictColor $Verdict

    if ($Progress -ge 0 -and $Progress -lt 100) {
        $track = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 76, 90)), 3.5
        $g.DrawEllipse($track, 4, 4, 24, 24)
        $track.Dispose()

        $arc = New-Object System.Drawing.Pen $ColorAccent, 3.5
        $arc.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $arc.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $sweep = [float](360.0 * [Math]::Min(100, [Math]::Max(0, $Progress)) / 100.0)
        if ($sweep -gt 0) { $g.DrawArc($arc, 4, 4, 24, 24, -90, $sweep) }
        $arc.Dispose()
    }
    else {
        $glow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(38, $color))
        $g.FillEllipse($glow, 1, 1, 30, 30)
        $glow.Dispose()

        $brush = New-Object System.Drawing.SolidBrush $color
        $g.FillEllipse($brush, 5, 5, 22, 22)
        $brush.Dispose()

        $hl = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(60, 255, 255, 255))
        $g.FillEllipse($hl, 9, 8, 9, 7)
        $hl.Dispose()
    }

    $g.Dispose()
    $handle = $bmp.GetHicon()
    $tmp = [System.Drawing.Icon]::FromHandle($handle)
    $icon = $tmp.Clone()
    $tmp.Dispose()
    $bmp.Dispose()
    [void][LW.Native]::DestroyIcon($handle)

    return $icon
}

function Get-SolidIcon {
    param([string]$Verdict)
    if (-not $script:IconCache.ContainsKey($Verdict)) {
        $script:IconCache[$Verdict] = New-TrafficIcon -Verdict $Verdict
    }
    return $script:IconCache[$Verdict]
}

# Диагностика: собрать все варианты иконок в один PNG
if ($DumpIcons) {
    $items = @(
        @{ Name = 'gray';   Icon = (New-TrafficIcon -Verdict 'gray') },
        @{ Name = 'green';  Icon = (New-TrafficIcon -Verdict 'green') },
        @{ Name = 'yellow'; Icon = (New-TrafficIcon -Verdict 'yellow') },
        @{ Name = 'red';    Icon = (New-TrafficIcon -Verdict 'red') },
        @{ Name = '25%';    Icon = (New-TrafficIcon -Verdict 'gray' -Progress 25) },
        @{ Name = '60%';    Icon = (New-TrafficIcon -Verdict 'gray' -Progress 60) }
    )

    $cell = 72
    $sheet = New-Object System.Drawing.Bitmap(($cell * $items.Count), 88)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear([System.Drawing.Color]::FromArgb(22, 24, 29))
    $font = New-Object System.Drawing.Font('Segoe UI', 8)

    for ($i = 0; $i -lt $items.Count; $i++) {
        $bmpIcon = $items[$i].Icon.ToBitmap()
        $g.DrawImage($bmpIcon, ($i * $cell + 20), 14, 32, 32)
        $bmpIcon.Dispose()
        $g.DrawString($items[$i].Name, $font, [System.Drawing.Brushes]::Gainsboro, ($i * $cell + 20), 54)
        $items[$i].Icon.Dispose()
    }

    $g.Dispose()
    $sheet.Save($DumpIcons, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    exit 0
}

# --------------------------------------------------------------------------
# Окно
# --------------------------------------------------------------------------

$form = New-Object System.Windows.Forms.Form
$form.Text = 'LocationWatch'
$form.Size = New-Object System.Drawing.Size(980, 720)
$form.MinimumSize = New-Object System.Drawing.Size(820, 600)
$form.StartPosition = 'CenterScreen'
$form.BackColor = $ColorBg
$form.ForeColor = $ColorText
$form.Font = $FontBase
$form.Icon = (Get-SolidIcon 'gray')

# --- шапка ---

$header = New-Object System.Windows.Forms.Panel
$header.Dock = 'Top'
$header.Height = 226
$header.BackColor = $ColorPanel
$header.Padding = New-Object System.Windows.Forms.Padding(0)
$form.Controls.Add($header)

$lampPanel = New-Object System.Windows.Forms.Panel
$lampPanel.Location = New-Object System.Drawing.Point(32, 22)
$lampPanel.Size = New-Object System.Drawing.Size(124, 182)
$lampPanel.BackColor = $ColorPanel
$header.Controls.Add($lampPanel)

$lblVerdict = New-Object System.Windows.Forms.Label
$lblVerdict.Location = New-Object System.Drawing.Point(182, 26)
$lblVerdict.Size = New-Object System.Drawing.Size(520, 44)
$lblVerdict.Font = $FontVerdict
$lblVerdict.ForeColor = $ColorMuted
$lblVerdict.Text = 'Сканирование не запускалось'
$lblVerdict.AutoEllipsis = $true
$header.Controls.Add($lblVerdict)

$lblSummary = New-Object System.Windows.Forms.Label
$lblSummary.Location = New-Object System.Drawing.Point(184, 74)
$lblSummary.Size = New-Object System.Drawing.Size(540, 44)
$lblSummary.Font = $FontBase
$lblSummary.ForeColor = $ColorMuted
$lblSummary.Text = 'Нажмите «Сканировать», чтобы проверить настройки Windows и браузеров.'
$header.Controls.Add($lblSummary)

$progressPanel = New-Object System.Windows.Forms.Panel
$progressPanel.Location = New-Object System.Drawing.Point(184, 128)
$progressPanel.Size = New-Object System.Drawing.Size(430, 10)
$progressPanel.BackColor = $ColorPanel2
$header.Controls.Add($progressPanel)

$lblProgress = New-Object System.Windows.Forms.Label
$lblProgress.Location = New-Object System.Drawing.Point(184, 144)
$lblProgress.Size = New-Object System.Drawing.Size(430, 20)
$lblProgress.Font = $FontSmall
$lblProgress.ForeColor = $ColorMuted
$lblProgress.Text = 'Готов к сканированию'
$header.Controls.Add($lblProgress)

$btnScan = New-Object System.Windows.Forms.Button
$btnScan.Text = 'Сканировать'
$btnScan.Location = New-Object System.Drawing.Point(636, 120)
$btnScan.Size = New-Object System.Drawing.Size(140, 44)
$btnScan.FlatStyle = 'Flat'
$btnScan.BackColor = $ColorAccent
$btnScan.ForeColor = [System.Drawing.Color]::White
$btnScan.Font = New-Object System.Drawing.Font('Segoe UI Semibold', 10, [System.Drawing.FontStyle]::Bold)
$btnScan.FlatAppearance.BorderSize = 0
$btnScan.Cursor = 'Hand'
$header.Controls.Add($btnScan)

$btnFolder = New-Object System.Windows.Forms.Button
$btnFolder.Text = 'Журнал'
$btnFolder.Location = New-Object System.Drawing.Point(788, 120)
$btnFolder.Size = New-Object System.Drawing.Size(140, 44)
$btnFolder.FlatStyle = 'Flat'
$btnFolder.BackColor = $ColorPanel2
$btnFolder.ForeColor = $ColorText
$btnFolder.FlatAppearance.BorderColor = $ColorBorder
$btnFolder.FlatAppearance.BorderSize = 1
$btnFolder.Cursor = 'Hand'
$header.Controls.Add($btnFolder)

$chkNetwork = New-Object System.Windows.Forms.CheckBox
$chkNetwork.Text = 'Проверять внешний IP (запрос к ipinfo.io — узнает ваш город)'
$chkNetwork.Location = New-Object System.Drawing.Point(184, 176)
$chkNetwork.Size = New-Object System.Drawing.Size(600, 24)
$chkNetwork.ForeColor = $ColorMuted
$chkNetwork.FlatStyle = 'Flat'
$chkNetwork.Checked = [bool]$Config.networkCheck
$header.Controls.Add($chkNetwork)

# --- список проблем и детали ---

$split = New-Object System.Windows.Forms.SplitContainer
$split.Dock = 'Fill'
$split.Orientation = 'Vertical'
$split.SplitterWidth = 8
$split.BackColor = $ColorBg
$split.Panel1.BackColor = $ColorBg
$split.Panel2.BackColor = $ColorBg
$split.Panel1.Padding = New-Object System.Windows.Forms.Padding(24, 12, 0, 8)
$split.Panel2.Padding = New-Object System.Windows.Forms.Padding(8, 12, 24, 8)
$form.Controls.Add($split)
try { $split.SplitterDistance = 600 } catch { }

$lblList = New-Object System.Windows.Forms.Label
$lblList.Text = 'ЧТО МЕШАЕТ ЗЕЛЁНОМУ'
$lblList.Dock = 'Top'
$lblList.Height = 26
$lblList.Font = $FontSmall
$lblList.ForeColor = $ColorMuted
$split.Panel1.Controls.Add($lblList)

$list = New-Object System.Windows.Forms.ListView
$list.Dock = 'Fill'
$list.View = 'Details'
$list.FullRowSelect = $true
$list.HideSelection = $false
$list.BorderStyle = 'None'
$list.BackColor = $ColorPanel2
$list.ForeColor = $ColorText
$list.HeaderStyle = 'None'
$list.MultiSelect = $false
[void]$list.Columns.Add('Уровень', 96)
[void]$list.Columns.Add('Проблема', 430)
$list.Font = $FontBase
$list.OwnerDraw = $true

# Собственная шапка таблицы: системный заголовок ListView не поддаётся тёмной теме
$listHeader = New-Object System.Windows.Forms.Panel
$listHeader.Dock = 'Top'
$listHeader.Height = 28
$listHeader.BackColor = $ColorPanel

$hdrLevel = New-Object System.Windows.Forms.Label
$hdrLevel.Text = 'УРОВЕНЬ'
$hdrLevel.Location = New-Object System.Drawing.Point(10, 8)
$hdrLevel.Size = New-Object System.Drawing.Size(88, 16)
$hdrLevel.Font = $FontSmall
$hdrLevel.ForeColor = $ColorMuted
$listHeader.Controls.Add($hdrLevel)

$hdrProblem = New-Object System.Windows.Forms.Label
$hdrProblem.Text = 'ПРОБЛЕМА'
$hdrProblem.Location = New-Object System.Drawing.Point(106, 8)
$hdrProblem.Size = New-Object System.Drawing.Size(300, 16)
$hdrProblem.Font = $FontSmall
$hdrProblem.ForeColor = $ColorMuted
$listHeader.Controls.Add($hdrProblem)

$listHeader.Add_Paint({
    param($sender, $e)
    $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 44, 49, 60), 1.0)
    $e.Graphics.DrawLine($pen, 0, ($sender.Height - 1), $sender.Width, ($sender.Height - 1))
    $pen.Dispose()
})

$split.Panel1.Controls.Add($list)
$split.Panel1.Controls.Add($listHeader)
$split.Panel1.Controls.SetChildIndex($list, 0)
$split.Panel1.Controls.SetChildIndex($listHeader, 1)
$split.Panel1.Controls.SetChildIndex($lblList, 2)

$list.Add_DrawColumnHeader({
    param($sender, $e)

    try {
        $g = $e.Graphics
        $rect = $e.Bounds
        $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 28, 31, 39))
        $g.FillRectangle($bg, $rect)
        $bg.Dispose()

        if ($e.ColumnIndex -ge 0) {
            $text = $list.Columns[$e.ColumnIndex].Text
            $textRect = New-Object System.Drawing.Rectangle(($rect.X + 10), $rect.Y, ($rect.Width - 12), $rect.Height)
            [System.Windows.Forms.TextRenderer]::DrawText($g, $text, $FontSmall, $textRect, [System.Drawing.Color]::FromArgb(255, 138, 147, 166), [System.Windows.Forms.TextFormatFlags]::VerticalCenter)
        }

        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 44, 49, 60), 1.0)
        $g.DrawLine($pen, $rect.Left, $rect.Bottom - 1, $rect.Right, $rect.Bottom - 1)
        $pen.Dispose()
    }
    catch { Write-UiError 'DrawColumnHeader' $_ }
})

$list.Add_DrawItem({
    param($sender, $e)
    # Отрисовка выполняется в DrawSubItem
})

$list.Add_DrawSubItem({
    param($sender, $e)

    $g = $e.Graphics
    $item = $e.Item
    $finding = $item.Tag

    $rowColor = [System.Drawing.Color]::FromArgb(255, 18, 20, 26)
    if ($e.Item.Selected) {
        $rowColor = [System.Drawing.Color]::FromArgb(255, 38, 52, 82)
    }
    elseif ($finding -and $finding.severity -eq 'critical') {
        $rowColor = [System.Drawing.Color]::FromArgb(255, 34, 24, 26)
    }

    $bg = New-Object System.Drawing.SolidBrush $rowColor
    $g.FillRectangle($bg, $e.Bounds)
    $bg.Dispose()

    $textColor = [System.Drawing.Color]::FromArgb(255, 200, 206, 220)
    if ($e.ColumnIndex -eq 0) {
        $textColor = if ($finding -and $finding.severity -eq 'critical') { $ColorRed } else { $ColorYellow }
    }

    $text = $item.SubItems[$e.ColumnIndex].Text
    $pad = if ($e.ColumnIndex -eq 0) { 10 } else { 8 }
    $textRect = New-Object System.Drawing.Rectangle(($e.Bounds.X + $pad), $e.Bounds.Y, ($e.Bounds.Width - $pad - 6), $e.Bounds.Height)

    [System.Windows.Forms.TextRenderer]::DrawText($g, $text, $list.Font, $textRect, $textColor, [System.Windows.Forms.TextFormatFlags]::VerticalCenter -bor [System.Windows.Forms.TextFormatFlags]::EndEllipsis)
})

$detailBox = New-Object System.Windows.Forms.TextBox
$detailBox.Dock = 'Fill'
$detailBox.Multiline = $true
$detailBox.ReadOnly = $true
$detailBox.BorderStyle = 'None'
$detailBox.BackColor = $ColorPanel2
$detailBox.ForeColor = $ColorText
$detailBox.Font = $FontBase
$detailBox.ScrollBars = 'Vertical'
$detailBox.WordWrap = $true
$detailBox.Text = 'Выберите строку слева, чтобы увидеть подробности и рекомендацию.'
$split.Panel2.Controls.Add($detailBox)

$lblDetails = New-Object System.Windows.Forms.Label
$lblDetails.Text = 'ПОДРОБНОСТИ'
$lblDetails.Dock = 'Top'
$lblDetails.Height = 26
$lblDetails.Font = $FontSmall
$lblDetails.ForeColor = $ColorMuted
$split.Panel2.Controls.Add($lblDetails)
$split.Panel2.Controls.SetChildIndex($detailBox, 0)

# --- статус-бар ---

$statusPanel = New-Object System.Windows.Forms.Panel
$statusPanel.Dock = 'Bottom'
$statusPanel.Height = 34
$statusPanel.BackColor = $ColorPanel
$form.Controls.Add($statusPanel)

$lblStatus = New-Object System.Windows.Forms.Label
$lblStatus.Dock = 'Fill'
$lblStatus.Padding = New-Object System.Windows.Forms.Padding(24, 0, 0, 0)
$lblStatus.TextAlign = 'MiddleLeft'
$lblStatus.Font = $FontSmall
$lblStatus.ForeColor = $ColorMuted
$lblStatus.Text = 'Готово к работе'
$statusPanel.Controls.Add($lblStatus)

$form.Controls.SetChildIndex($split, 0)
$form.Controls.SetChildIndex($statusPanel, 1)
$form.Controls.SetChildIndex($header, 2)

# --------------------------------------------------------------------------
# Отрисовка
# --------------------------------------------------------------------------

function Get-RoundedRectPath {
    param([System.Drawing.RectangleF]$Rect, [float]$Radius)

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $Radius * 2
    $path.AddArc($Rect.X, $Rect.Y, $d, $d, 180, 90)
    $path.AddArc($Rect.Right - $d, $Rect.Y, $d, $d, 270, 90)
    $path.AddArc($Rect.Right - $d, $Rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($Rect.X, $Rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

$lampPanel.Add_Paint({
    param($sender, $e)

    $g = $e.Graphics
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

    $housing = New-Object System.Drawing.RectangleF(0, 0, 124, 182)
    $path = Get-RoundedRectPath -Rect $housing -Radius 22
    $brush = New-Object System.Drawing.SolidBrush $ColorPanel2
    $g.FillPath($brush, $path)
    $brush.Dispose()
    $pen = New-Object System.Drawing.Pen $ColorBorder, 1
    $g.DrawPath($pen, $path)
    $pen.Dispose()
    $path.Dispose()

    $lampSize = 66
    $cx = 62
    $positions = @(30, 88, 146)
    $names = @('red', 'yellow', 'green')

    for ($i = 0; $i -lt 3; $i++) {
        $active = ($script:Verdict -eq $names[$i])
        $cy = $positions[$i]

        $baseColor = switch ($names[$i]) {
            'red'    { $ColorRed }
            'yellow' { $ColorYellow }
            default  { $ColorGreen }
        }

        if ($active) {
            $glow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(46, $baseColor))
            $g.FillEllipse($glow, $cx - 40, $cy - 40, 80, 80)
            $glow.Dispose()
            $on = New-Object System.Drawing.SolidBrush $baseColor
            $g.FillEllipse($on, $cx - 26, $cy - 26, 52, 52)
            $on.Dispose()
            $hl = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 255, 255, 255))
            $g.FillEllipse($hl, $cx - 16, $cy - 19, 20, 14)
            $hl.Dispose()
        }
        else {
            $off = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 34, 38, 47))
            $g.FillEllipse($off, $cx - 26, $cy - 26, 52, 52)
            $off.Dispose()
            $ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(60, $baseColor)), 1.5
            $g.DrawEllipse($ring, $cx - 26, $cy - 26, 52, 52)
            $ring.Dispose()
        }
    }
})

$progressPanel.Add_Paint({
    param($sender, $e)

    $g = $e.Graphics
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

    $rect = New-Object System.Drawing.RectangleF(0, 0, $progressPanel.Width, 10)
    $bgPath = Get-RoundedRectPath -Rect $rect -Radius 5
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 28, 31, 39))
    $g.FillPath($bg, $bgPath)
    $bg.Dispose()
    $bgPath.Dispose()

    $pct = [Math]::Max(0, [Math]::Min(100, $script:ProgressValue))
    if ($pct -gt 0) {
        $w = [Math]::Max(10, $progressPanel.Width * $pct / 100.0)
        $fillRect = New-Object System.Drawing.RectangleF(0, 0, $w, 10)
        $fillPath = Get-RoundedRectPath -Rect $fillRect -Radius 5
        $fill = New-Object System.Drawing.SolidBrush $ColorAccent
        $g.FillPath($fill, $fillPath)
        $fill.Dispose()
        $fillPath.Dispose()
    }
})

$list.Add_DrawColumnHeader({
    param($sender, $e)
    $e.DrawDefault = $true
})

$list.Add_SelectedIndexChanged({
    if ($list.SelectedItems.Count -eq 0) { return }
    $item = $list.SelectedItems[0]
    $finding = $item.Tag
    if (-not $finding) { return }

    $levelText = switch ($finding.severity) {
        'critical' { 'КРИТИЧНО' }
        'warning'  { 'ВНИМАНИЕ' }
        default    { 'СПРАВКА' }
    }

    $text = @()
    $text += "$levelText · $($finding.category.ToUpper())"
    $text += ''
    $text += $finding.title
    $text += ''
    $text += $finding.detail
    $text += ''
    $text += 'Что сделать:'
    $text += $finding.fix

    $detailBox.Text = ($text -join [Environment]::NewLine)
})

# --------------------------------------------------------------------------
# Сканирование
# --------------------------------------------------------------------------

function Update-Tray {
    if (-not $script:Notify) { return }

    if ($script:Scanning) {
        $pct = [int][Math]::Round($script:ProgressValue)
        if ($pct -ne $script:LastTrayPercent) {
            $script:LastTrayPercent = $pct
            $newIcon = New-TrafficIcon -Verdict 'gray' -Progress $pct
            $old = $script:ArcIcon
            $script:Notify.Icon = $newIcon
            $script:ArcIcon = $newIcon
            if ($old) { $old.Dispose() }
        }

        $text = 'LocationWatch: сканирование {0:N0}%' -f $script:ProgressValue
        $script:Notify.Text = if ($text.Length -gt 63) { $text.Substring(0, 63) } else { $text }
        return
    }

    if ($script:ArcIcon) { $script:ArcIcon.Dispose(); $script:ArcIcon = $null }
    $script:Notify.Icon = Get-SolidIcon $script:Verdict

    if ($script:LastResult) {
        $problems = $script:LastResult.counts.critical + $script:LastResult.counts.warning
        $label = switch ($script:Verdict) {
            'green'  { 'всё чисто' }
            'yellow' { "замечаний: $problems" }
            default  { "проблем: $problems" }
        }
        $text = "LocationWatch: $label"
    }
    else {
        $text = 'LocationWatch: сканирование не запускалось'
    }

    $script:Notify.Text = if ($text.Length -gt 63) { $text.Substring(0, 63) } else { $text }
}

function Set-Lamps {
    $lampPanel.Invalidate()
    $progressPanel.Invalidate()
    Update-Tray
}

function Start-Scan {
    if ($script:Scanning) { return }

    $script:Scanning = $true
    $script:ProgressValue = 0
    $script:ProgressText = 'Запуск сканирования...'
    $script:Verdict = 'gray'
    $script:LastResult = $null
    $script:LastTrayPercent = -1

    $list.Items.Clear()
    $detailBox.Text = 'Идёт сканирование...'
    $lblVerdict.Text = 'Сканирование...'
    $lblVerdict.ForeColor = $ColorText
    $lblSummary.Text = 'Проверяю службу Windows, разрешения приложений, браузеры и расширения.'
    $lblProgress.Text = $script:ProgressText
    $btnScan.Enabled = $false
    $lblStatus.Text = 'Сканирование'
    Set-Lamps

    $sync = [hashtable]::Synchronized(@{
        Percent = 0
        Message = 'Запуск...'
        Done    = $false
        Result  = $null
        Error   = $null
    })
    $script:ScanSync = $sync

    $corePath = Join-Path $PSScriptRoot 'LocationWatch.Core.ps1'
    $networkCheck = [bool]$chkNetwork.Checked
    $cfgPath = $ConfigPath

    $script:ScanPowerShell = [powershell]::Create()
    [void]$script:ScanPowerShell.AddScript({
        param($corePath, $sync, $configPath, $networkCheck)

        try {
            . $corePath
            $cfg = Get-LocationWatchConfig -ConfigPath $configPath
            $res = Invoke-LocationAudit -Config $cfg -NetworkCheck:$networkCheck -Progress {
                param($percent, $message)
                $sync.Percent = $percent
                $sync.Message = $message
            }
            $sync.Result = $res
        }
        catch {
            $sync.Error = $_.Exception.Message
        }
        finally {
            $sync.Done = $true
        }
    }).AddArgument($corePath).AddArgument($sync).AddArgument($cfgPath).AddArgument($networkCheck)

    $script:ScanHandle = $script:ScanPowerShell.BeginInvoke()
}

function Complete-Scan {
    $sync = $script:ScanSync
    if (-not $sync -or -not $sync.Done) { return }

    try {
        if ($script:ScanHandle) { [void]$script:ScanPowerShell.EndInvoke($script:ScanHandle) }
    }
    catch { }
    finally {
        if ($script:ScanPowerShell) { $script:ScanPowerShell.Dispose() }
        $script:ScanPowerShell = $null
        $script:ScanHandle = $null
    }

    $script:Scanning = $false
    $btnScan.Enabled = $true

    if ($sync.Error) {
        $script:Verdict = 'red'
        $lblVerdict.Text = 'Ошибка сканирования'
        $lblVerdict.ForeColor = $ColorRed
        $lblSummary.Text = [string]$sync.Error
        $lblProgress.Text = 'Сканирование прервано'
        Set-Lamps
        return
    }

    $result = $sync.Result
    $script:LastResult = $result
    $script:Verdict = $result.verdict

    $verdictText = switch ($result.verdict) {
        'green'  { 'Всё чисто' }
        'yellow' { 'Есть замечания' }
        default  { 'Есть проблемы' }
    }

    $lblVerdict.Text = $verdictText
    $lblVerdict.ForeColor = Get-VerdictColor $result.verdict

    $problems = $result.counts.critical + $result.counts.warning
    $lblSummary.Text = ('Критичных: {0} · предупреждений: {1} · справочно: {2}' -f $result.counts.critical, $result.counts.warning, $result.counts.info)
    $script:ProgressValue = 100
    $lblProgress.Text = ('Сканирование завершено в {0}' -f (Get-Date -Format 'HH:mm:ss'))

    $list.BeginUpdate()
    $list.Items.Clear()
    foreach ($finding in $result.findings) {
        if ($finding.severity -eq 'info') { continue }
        $level = if ($finding.severity -eq 'critical') { 'КРИТИЧНО' } else { 'ВНИМАНИЕ' }
        $item = New-Object System.Windows.Forms.ListViewItem($level)
        [void]$item.SubItems.Add($finding.title)
        $item.Tag = $finding
        $item.ForeColor = if ($finding.severity -eq 'critical') { $ColorRed } else { $ColorYellow }
        [void]$list.Items.Add($item)
    }
    $list.EndUpdate()

    if ($list.Items.Count -gt 0) {
        $list.Items[0].Selected = $true
        $list.Select()
    }
    else {
        $detailBox.Text = 'Проблем не найдено. Список пуст, светофор зелёный.'
    }

    $signals = $result.signals
    $lblStatus.Text = ('Браузеры: {0} · расширения: {1} · native-хосты: {2} · записей доступа: {3}' -f `
        $signals.counts.browsers, $signals.counts.extensions, $signals.counts.nativeHosts, $signals.windows.consentEntries)

    Set-Lamps

    $balloon = if ($result.verdict -eq 'green') { 'Всё чисто: проблем не найдено.' } else { "Найдено проблем: $problems" }
    try {
        $script:Notify.ShowBalloonTip(4000, 'LocationWatch', $balloon, [System.Windows.Forms.ToolTipIcon]::Info)
    }
    catch { }

    if ($ScreenshotPath -and -not $script:ScreenshotTaken) {
        $script:ScreenshotTaken = $true
        $form.TopMost = $true
        $form.Activate()
        $form.Refresh()
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 600

        # DrawToBitmap не зависит от перекрытия другими окнами
        $bmp = New-Object System.Drawing.Bitmap($form.Width, $form.Height)
        $form.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $form.Width, $form.Height)))
        $bmp.Save($ScreenshotPath, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $form.TopMost = $false
        $form.Close()
    }
}

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 150
$timer.Add_Tick({
    if ($script:Scanning -and $script:ScanSync) {
        $sync = $script:ScanSync
        $script:ProgressValue = [double]$sync.Percent
        $script:ProgressText = [string]$sync.Message
        $lblProgress.Text = $script:ProgressText

        $progressPanel.Invalidate()
        Update-Tray

        if ($sync.Done) { Complete-Scan }
    }
})
$timer.Start()

# --------------------------------------------------------------------------
# Трей
# --------------------------------------------------------------------------

$script:Notify = New-Object System.Windows.Forms.NotifyIcon
$script:Notify.Icon = (Get-SolidIcon 'gray')
$script:Notify.Text = 'LocationWatch'
$script:Notify.Visible = $true

$menu = New-Object System.Windows.Forms.ContextMenuStrip
$menu.Items.Add('Открыть окно') | Out-Null
$menu.Items.Add('Сканировать') | Out-Null
$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator)) | Out-Null
$menu.Items.Add('Выход') | Out-Null

$menu.Items[0].Add_Click({
    $form.Show()
    $form.WindowState = 'Normal'
    $form.Activate()
})
$menu.Items[1].Add_Click({ Start-Scan })
$menu.Items[3].Add_Click({
    $script:Notify.Visible = $false
    $form.Close()
})

$script:Notify.ContextMenuStrip = $menu
$script:Notify.Add_DoubleClick({
    $form.Show()
    $form.WindowState = 'Normal'
    $form.Activate()
})

$btnScan.Add_Click({ Start-Scan })

$btnFolder.Add_Click({
    Start-Process -FilePath 'explorer.exe' -ArgumentList $script:OutDir
})

$form.Add_Resize({
    if ($form.WindowState -eq 'Minimized') {
        $form.Hide()
        try {
            $script:Notify.ShowBalloonTip(2000, 'LocationWatch', 'Свернуто в трей. Двойной щелчок — открыть.', [System.Windows.Forms.ToolTipIcon]::Info)
        }
        catch { }
    }
})

$form.Add_FormClosing({
    $timer.Stop()
    $script:Notify.Visible = $false
    $script:Notify.Dispose()
    foreach ($icon in $script:IconCache.Values) { $icon.Dispose() }
})

$form.Add_Shown({
    $form.Activate()
    if ($AutoScan) { Start-Scan }

    if ($AutoCloseSec -gt 0) {
        $script:CloseTimer = New-Object System.Windows.Forms.Timer
        $script:CloseTimer.Interval = $AutoCloseSec * 1000
        $script:CloseTimer.Add_Tick({
            $script:CloseTimer.Stop()
            $form.Close()
        })
        $script:CloseTimer.Start()
    }
})

if ($Minimized) {
    $form.WindowState = 'Minimized'
    $form.ShowInTaskbar = $false
}

[System.Windows.Forms.Application]::Run($form)

