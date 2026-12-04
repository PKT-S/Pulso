# Opens the installed Pulso widget as the normal user; it starts the agent itself, through Windows' permission prompt.
# Administrator is needed for: CPU temperature and power (PawnIO driver) and finding the game server
# from the game's UDP traffic (ETW). It only runs elevated from Program Files (see scripts\install.cmd).
$ErrorActionPreference = 'Stop'
# Like the Start-menu shortcut: through Microsoft's signed hosts, so Smart App Control's verdict on an unsigned exe
# does not matter (see install.ps1); conhost --headless keeps dotnet.exe's console hidden.
$dll = Join-Path $env:ProgramFiles 'Pulso\Pulso.Widget.dll'
if (-not (Test-Path $dll)) { throw 'Pulso no está instalado. Ejecuta antes scripts\install.cmd' }
# The same x64 dotnet.exe as the shortcut (install.ps1, Get-LaunchDotnet): on Windows on ARM it is dotnet\x64.
$arm = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [Runtime.InteropServices.Architecture]::Arm64
$dotnet = Join-Path $env:ProgramFiles $(if ($arm) { 'dotnet\x64\dotnet.exe' } else { 'dotnet\dotnet.exe' })
Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\conhost.exe') -ArgumentList '--headless', "`"$dotnet`"", "`"$dll`"", '--start-agent' -WorkingDirectory (Split-Path $dll)
