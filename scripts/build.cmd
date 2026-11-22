@echo off
rem Runs build.ps1 bypassing the execution policy for this one run only (the system policy is unchanged).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
pause
