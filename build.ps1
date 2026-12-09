#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает LocationWatch.exe и пакет для релиза.

.DESCRIPTION
    Использует только компилятор из состава .NET Framework (csc.exe),
    поэтому не требует Visual Studio или .NET SDK.

.PARAMETER OutputDirectory
    Куда положить exe и zip. По умолчанию dist/.

.PARAMETER SkipSmokeTest
    Не запускать проверку собранного exe.

.EXAMPLE
    .\build.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [switch]$SkipSmokeTest
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$src = Join-Path $root 'src'

# Windows PowerShell 5.1 не раскрывает $PSScriptRoot в значениях параметров по умолчанию
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "Не найден компилятор .NET Framework: $csc"
}

Write-Host '1/5 Иконка'
& (Join-Path $root 'build\make-assets.ps1') | Out-Null
$icon = Join-Path $root 'build\app.ico'
if (-not (Test-Path -LiteralPath $icon)) { throw 'Не удалось создать build/app.ico' }

Write-Host '2/5 Версия'
$versionMatch = Select-String -Path (Join-Path $src 'MainForm.cs') -Pattern 'AppVersion\s*=\s*"([0-9.]+)"'
$version = if ($versionMatch) { $versionMatch.Matches[0].Groups[1].Value } else { '0.0.0' }
Write-Host "     $version"

Write-Host '3/5 Компиляция'
$exe = Join-Path $root 'LocationWatch.exe'
$sources = @(Get-ChildItem -LiteralPath $src -Filter '*.cs' | ForEach-Object { $_.FullName })

$cscArguments = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/codepage:65001',
    ('/win32icon:' + $icon),
    ('/win32manifest:' + (Join-Path $src 'app.manifest')),
    ('/out:' + $exe),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    '/r:System.Management.dll',
    '/r:System.ServiceProcess.dll',
    '/r:System.Web.Extensions.dll'
) + $sources

# Собираем строку аргументов вручную и запускаем через ProcessStartInfo:
# так PowerShell 5.1 не разбирает ':' в путях и не ломает параметры csc.
$quoted = foreach ($argument in $cscArguments) {
    if ($argument -match '[\s"]') { '"' + ($argument -replace '"', '\"') + '"' } else { $argument }
}
$argumentLine = $quoted -join ' '

$startInfo = New-Object System.Diagnostics.ProcessStartInfo
$startInfo.FileName = $csc
$startInfo.Arguments = $argumentLine
$startInfo.UseShellExecute = $false
$startInfo.CreateNoWindow = $true

$compiler = [System.Diagnostics.Process]::Start($startInfo)
if (-not $compiler.WaitForExit(120000)) {
    $compiler.Kill()
    throw 'csc не завершился за 120 секунд'
}

if ($compiler.ExitCode -ne 0) { throw "csc завершился с кодом $($compiler.ExitCode)" }

Write-Host '4/5 Проверка'
if (-not $SkipSmokeTest) {
    $probeDir = Join-Path ([System.IO.Path]::GetTempPath()) ('locationwatch-build-' + [guid]::NewGuid().ToString('n'))
    New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
    $result = Join-Path $probeDir 'result.txt'

    & $exe -scanonly $result

    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Path -LiteralPath $result) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 200
    }

    if (-not (Test-Path -LiteralPath $result)) { throw 'Сканер не ответил за 60 секунд' }

    $first = Get-Content -LiteralPath $result -TotalCount 1
    if ($first -notmatch '^verdict=(green|yellow|red)$') { throw "Неожиданный ответ сканера: $first" }

    Write-Host "     $first"
    Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host '5/5 Пакет'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

$artifacts = @(
    @{ Source = $exe;                              Name = 'LocationWatch.exe' },
    @{ Source = (Join-Path $root 'README.md');     Name = 'README.md' },
    @{ Source = (Join-Path $root 'LICENSE');       Name = 'LICENSE' },
    @{ Source = (Join-Path $root 'Run-LocationWatch.cmd'); Name = 'Run-LocationWatch.cmd' }
)

$packFiles = @()
foreach ($artifact in $artifacts) {
    $target = Join-Path $OutputDirectory $artifact.Name
    Copy-Item -LiteralPath $artifact.Source -Destination $target -Force
    $packFiles += $target
}

$zip = Join-Path $OutputDirectory ("LocationWatch-$version.zip")
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path $packFiles -DestinationPath $zip -CompressionLevel Optimal

Write-Host ''
Write-Host "Готово: $exe"
Write-Host "Пакет:  $zip"
