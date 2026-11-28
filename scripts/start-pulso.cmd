@echo off
rem Opens Pulso (the widget, which starts the agent as administrator). Bypasses the execution policy only for this one
rem script run; the system-wide policy is left as it is.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-pulso.ps1"
