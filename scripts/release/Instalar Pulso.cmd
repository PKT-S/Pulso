@echo off
chcp 65001 >nul
rem The prebuilt release's double click (copied to the top of the ZIP by package-release.ps1): runs
rem scripts\install.cmd, which installs it without the .NET SDK or compiling.
rem Opened from inside the downloaded ZIP, Windows extracts only this file to a temporary folder: say so.
if not exist "%~dp0scripts\install.cmd" (
  echo.
  echo   Pulso no está descomprimido.
  echo.
  echo   Has abierto este archivo desde dentro del ZIP. Primero descomprímelo:
  echo   clic derecho en el ZIP ^> «Extraer todo...», y después abre «Instalar Pulso.cmd»
  echo   desde la carpeta descomprimida.
  echo.
  pause
  exit /b 1
)
call "%~dp0scripts\install.cmd"
