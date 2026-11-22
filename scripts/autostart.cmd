@echo off
rem Starts Pulso at sign-in (scheduled task). Bypasses the execution policy for this one run only.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-autostart.ps1"
pause
