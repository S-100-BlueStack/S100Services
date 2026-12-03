@echo off
setlocal EnableExtensions DisableDelayedExpansion
title ProductCatalogue - Clean Rebuild
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Rebuild-ProductCatalogue.ps1"
set "RESULT=%ERRORLEVEL%"
echo.
if not "%RESULT%"=="0" echo Rebuild failed. Review the diagnostics above. No source was reset.
pause
exit /b %RESULT%
