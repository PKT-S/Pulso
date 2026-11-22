# Removes Pulso: the sign-in task, the running agent and Program Files\Pulso. Asks for administrator by itself.
# Your recorded sessions stay in %ProgramData%\Pulso; delete that folder too if you want them gone.
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    return
}
Unregister-ScheduledTask -TaskName 'Pulso' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process Pulso.Agent, Pulso.Widget -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Pulso.lnk') -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800
$dir = Join-Path $env:ProgramFiles 'Pulso'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
Write-Host "Pulso desinstalado. Tus sesiones siguen en $env:ProgramData\Pulso"
