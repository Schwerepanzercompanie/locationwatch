#Requires -Version 5.1
<#
.SYNOPSIS
    Публикует проект на GitHub: ставит gh, входит, создаёт репозиторий, пушит main и тег.

.DESCRIPTION
    Запускать из обычного PowerShell (не из песочницы): нужен доступ в интернет
    и вход в GitHub через браузер.

.PARAMETER RepoName
    Имя репозитория. По умолчанию locationwatch.

.PARAMETER Visibility
    private или public.

.PARAMETER Tag
    Тег, который запустит release-workflow. По умолчанию v1.1.1.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\publish-github.ps1
#>
[CmdletBinding()]
param(
    [string]$RepoName = 'locationwatch',
    [ValidateSet('private', 'public')]
    [string]$Visibility = 'private',
    [string]$Tag = 'v1.2.0'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Write-Step {
    param([string]$Text)
    Write-Host ''
    Write-Host "== $Text" -ForegroundColor Cyan
}

function Refresh-Path {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = $machine + ';' + $user
}

Write-Step 'GitHub CLI'
$gh = Get-Command gh -ErrorAction SilentlyContinue
if (-not $gh) {
    Write-Host 'gh не найден — устанавливаю через winget...'
    winget install --id GitHub.cli -e --source winget --accept-package-agreements --accept-source-agreements
    Refresh-Path
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $gh) {
        throw 'Не удалось установить gh. Поставьте вручную: winget install GitHub.cli'
    }
}
Write-Host $gh.Source

Write-Step 'Вход в GitHub'
& gh auth status 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Host 'Откроется браузер: подтвердите вход и введите код.'
    & gh auth login --hostname github.com --git-protocol https --web
    if ($LASTEXITCODE -ne 0) { throw 'Вход не выполнен' }
}

$owner = (& gh api user --jq '.login').Trim()
if (-not $owner) { throw 'Не удалось определить аккаунт GitHub' }
Write-Host "Аккаунт: $owner"

Write-Step 'Ссылки на репозиторий в документации'
$documents = @('README.md', 'SECURITY.md', '.github/ISSUE_TEMPLATE/config.yml')
foreach ($document in $documents) {
    $path = Join-Path $root $document
    if (-not (Test-Path -LiteralPath $path)) { continue }

    $text = [System.IO.File]::ReadAllText($path)
    if ($text.IndexOf('<owner>', [StringComparison]::Ordinal) -lt 0) { continue }

    $text = $text.Replace('<owner>', $owner)
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  $document"
}

$readmePath = Join-Path $root 'README.md'
$readme = [System.IO.File]::ReadAllText($readmePath)
if ($readme.IndexOf('badge.svg', [StringComparison]::Ordinal) -lt 0 -and $readme.IndexOf('![Версия]', [StringComparison]::Ordinal) -ge 0) {
    $badge = "![build](https://github.com/$owner/$RepoName/actions/workflows/build.yml/badge.svg)"
    $readme = $readme.Replace('![Версия]', $badge + "`n![Версия]")
    [System.IO.File]::WriteAllText($readmePath, $readme, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host '  README.md: бейдж сборки'
}

if (-not (git config user.email)) {
    git config user.email "$owner@users.noreply.github.com"
    git config user.name $owner
}

git add -A
git diff --cached --quiet
if ($LASTEXITCODE -ne 0) {
    git commit -m 'docs: ссылки на GitHub-репозиторий' | Out-Null
    Write-Host '  коммит с ссылками создан'
}

Write-Step 'Репозиторий'
& gh repo view "$owner/$RepoName" 2>$null | Out-Null
$repositoryExists = ($LASTEXITCODE -eq 0)

if ($repositoryExists) {
    Write-Host "Репозиторий $owner/$RepoName уже существует"

    git remote remove origin 2>$null | Out-Null
    git remote add origin "https://github.com/$owner/$RepoName.git"
    git push -u origin main
}
else {
    & gh repo create "$owner/$RepoName" "--$Visibility" --source . --remote origin --push `
        --description 'Аудит того, кто может узнать ваше местоположение в Windows'

    if ($LASTEXITCODE -ne 0) { throw 'Не удалось создать репозиторий' }
}

Write-Step "Тег $Tag"
# Пересоздаём тег на текущем коммите: в него уже попали ссылки на репозиторий
git tag -d $Tag 2>$null | Out-Null
git tag -a $Tag -m "LocationWatch $Tag"
git push origin $Tag
if ($LASTEXITCODE -ne 0) {
    Write-Host "Не удалось отправить тег. Проверьте: git tag --list $Tag" -ForegroundColor Yellow
}

Write-Step 'Описание и темы репозитория'
& gh repo edit "$owner/$RepoName" `
    --description 'Аудит того, кто может узнать ваше местоположение в Windows' `
    --add-topic windows,privacy,geolocation,security-tools,csharp,winforms 2>$null | Out-Null

Write-Host ''
Write-Host "Готово: https://github.com/$owner/$RepoName" -ForegroundColor Green
Write-Host "Release-workflow соберёт exe: https://github.com/$owner/$RepoName/actions"
