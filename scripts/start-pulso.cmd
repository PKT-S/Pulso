@echo off
chcp 65001 >nul
rem Opened from inside the downloaded ZIP, Windows extracts only this file to a temporary folder: the scripts next to it
rem are missing. Say so instead of PowerShell's "the argument for -File does not exist".
if not exist "%~dp0start-pulso.ps1" (
  echo.
  echo   Pulso no está descomprimido.
  echo.
  echo   Has abierto este archivo desde dentro del ZIP. Primero descomprímelo:
  echo   clic derecho en el ZIP ^> «Extraer todo...», y después abre scripts\start-pulso.cmd
  echo   desde la carpeta descomprimida.
  echo.
  pause
  exit /b 1
)
rem Opens Pulso (the widget, which starts the agent as administrator). Bypasses the execution policy only for this one
rem script run; the system-wide policy is left as it is.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-pulso.ps1"
