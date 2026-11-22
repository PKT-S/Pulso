@echo off
rem Runs install.ps1 bypassing the execution policy for this one run only (the system policy is unchanged).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
pause
