@echo off
rem Runs uninstall.ps1 bypassing the execution policy for this one run only (the system policy is unchanged).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
pause
