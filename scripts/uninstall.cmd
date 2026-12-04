@echo off
chcp 65001 >nul
rem Opened from inside the downloaded ZIP, Windows extracts only this file to a temporary folder: the scripts next to it
rem are missing. Say so instead of PowerShell's "the argument for -File does not exist".
if not exist "%~dp0uninstall.ps1" (
  echo.
  echo   Pulso no está descomprimido.
  echo.
  echo   Has abierto este archivo desde dentro del ZIP. Primero descomprímelo:
  echo   clic derecho en el ZIP ^> «Extraer todo...», y después abre scripts\uninstall.cmd
  echo   desde la carpeta descomprimida.
  echo.
  pause
  exit /b 1
)
rem Runs uninstall.ps1 bypassing the execution policy for this one run only (the system policy is unchanged).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
pause
