# Publishes the agent and the widget to dist\build and runs the tests against them.
# Then scripts\install.cmd copies it to Program Files, the only place it runs as administrator.
# dist\build.ok marks a build whose tests passed: install.cmd only installs a build that has it and is newer than
# the source, and compiles again otherwise.
param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'   # this process only: the .NET SDK sends no usage data
$env:DOTNET_NOLOGO = '1'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$ok = Join-Path $root 'dist\build.ok'
Remove-Item $ok -ErrorAction SilentlyContinue
if (-not (Test-Path "$root\agent\tools\presentmon\PresentMon.exe")) { & "$PSScriptRoot\get-presentmon.ps1" }
foreach ($p in 'Pulso.Agent', 'Pulso.Widget') {
    & $Dotnet publish "$root\agent\$p" -c Release -o "$root\dist\build" --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "No se pudo compilar $p" }
}
# The tests, against the files just built: a failure stops here, before anything can be installed.
& "$PSScriptRoot\test.ps1" -Dotnet $Dotnet
if ($LASTEXITCODE -ne 0) { throw "Fallaron $LASTEXITCODE tests: no lo instales" }
Set-Content $ok (Get-Date -Format o)
Write-Host "Listo: $root\dist\build. Instalalo con scripts\install.cmd"
