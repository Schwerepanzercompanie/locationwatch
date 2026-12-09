@echo off
setlocal
set "EXE=%~dp0LocationWatch.exe"
set "PS1=%~dp0LocationWatch.UI.ps1"

if exist "%EXE%" (
    start "" "%EXE%" %*
    exit /b 0
)

if exist "%PS1%" (
    where pwsh.exe >nul 2>&1
    if not errorlevel 1 (
        start "" pwsh.exe -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%PS1%" %*
        exit /b 0
    )
    start "" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%PS1%" %*
    exit /b 0
)

echo LocationWatch.exe not found next to this file.
pause
exit /b 1