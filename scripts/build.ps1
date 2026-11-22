# Builds the dashboard and publishes the agent (with the dashboard inside) to dist\build.
# Then scripts\install.cmd copies it to Program Files, the only place it runs as administrator.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not (Test-Path "$root\agent\tools\presentmon\PresentMon.exe")) { & "$PSScriptRoot\get-presentmon.ps1" }
Push-Location "$root\web"
try { npm ci --ignore-scripts; npm run build } finally { Pop-Location }
dotnet publish "$root\agent\Pulso.Agent" -c Release -o "$root\dist\build" --nologo
dotnet publish "$root\agent\Pulso.Widget" -c Release -o "$root\dist\build" --nologo
Write-Host "Listo: $root\dist\build. Instalalo con scripts\install.cmd"
