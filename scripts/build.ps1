# Publishes the agent and the widget to dist\build.
# Then scripts\install.cmd copies it to Program Files, the only place it runs as administrator.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not (Test-Path "$root\agent\tools\presentmon\PresentMon.exe")) { & "$PSScriptRoot\get-presentmon.ps1" }
dotnet publish "$root\agent\Pulso.Agent" -c Release -o "$root\dist\build" --nologo
dotnet publish "$root\agent\Pulso.Widget" -c Release -o "$root\dist\build" --nologo
# The tests, against the files just built: a failure stops here, before anything can be installed.
& "$PSScriptRoot\test.ps1"
if ($LASTEXITCODE -ne 0) { throw "Fallaron $LASTEXITCODE tests: no lo instales" }
Write-Host "Listo: $root\dist\build. Instalalo con scripts\install.cmd"
