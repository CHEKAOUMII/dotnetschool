@echo off
setlocal
title Nibras - Server release
set "mode=Publish"
if /i "%~1"=="build" set "mode=Build"
if /i "%~1"=="check" set "mode=Check"
if /i "%~1"=="rollback" set "mode=Rollback"
if not "%~1"=="" if "%mode%"=="Publish" (
  echo Usage: Publish-Nibras.cmd [check^|build^|rollback]
  exit /b 2
)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0Publish-Nibras.ps1" -Mode %mode% -OutputDirectory "%~dp0."
set "rc=%errorlevel%"
if not "%rc%"=="0" echo Nibras operation did not complete. Review the error above.
if not defined NIBRAS_NO_PAUSE pause
exit /b %rc%
