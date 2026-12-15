@echo off
chcp 65001 >nul
title Aether - debug launch
cd /d "%~dp0"
echo ========================================
echo   Aether Debug Launcher
echo   Folder: %CD%
echo ========================================
echo.
echo Log file:
echo   %LOCALAPPDATA%\Aether\logs\launcher.log
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [!] dotnet NOT found in PATH
  echo     Install .NET 8 SDK:
  echo     https://dotnet.microsoft.com/download/dotnet/8.0
  echo.
) else (
  echo [OK] dotnet SDKs:
  dotnet --list-sdks
  echo.
)

powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Aether.ps1" -Visible
set ERR=%ERRORLEVEL%
echo.
echo Exit code: %ERR%
echo.
if not "%ERR%"=="0" (
  echo --- last lines of launcher.log ---
  if exist "%LOCALAPPDATA%\Aether\logs\launcher.log" (
    powershell -NoProfile -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\Aether\logs\launcher.log -Tail 40"
  ) else (
    echo (log file not created)
  )
  echo.
)
pause
exit /b %ERR%
