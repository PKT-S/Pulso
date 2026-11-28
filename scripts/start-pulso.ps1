# Opens the installed Pulso widget as the normal user; it starts the agent itself, through Windows' permission prompt.
# Administrator is needed for: CPU temperature and power (PawnIO driver) and finding the game server
# from the game's UDP traffic (ETW). It only runs elevated from Program Files (see scripts\install.cmd).
$ErrorActionPreference = 'Stop'
$exe = Join-Path $env:ProgramFiles 'Pulso\Pulso.Widget.exe'
if (-not (Test-Path $exe)) { throw 'Pulso no está instalado. Ejecuta antes scripts\install.cmd' }
Start-Process -FilePath $exe -ArgumentList '--start-agent' -WorkingDirectory (Split-Path $exe)
