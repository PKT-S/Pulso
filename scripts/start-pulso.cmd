@echo off
rem Starts Pulso (agent as administrator + dashboard). Bypasses the execution policy only for this one script run;
rem the system-wide policy is left as it is.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-pulso.ps1"
