@echo off
rem SPDX-License-Identifier: GPL-3.0-only
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0pack_installer.ps1" %*
exit /b %ERRORLEVEL%
