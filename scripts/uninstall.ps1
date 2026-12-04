# Removes Pulso: the sign-in task, the running agent and Program Files\Pulso. Asks for administrator by itself.
# Your recorded sessions stay in %ProgramData%\Pulso; delete that folder too if you want them gone.
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    return
}
Unregister-ScheduledTask -TaskName 'Pulso' -Confirm:$false -ErrorAction SilentlyContinue
# The widget first asked to close (WM_CLOSE): it gives back the strip of screen it may be keeping for itself.
# (Pulso.Widget.exe, or dotnet.exe running the installed Pulso.Widget.dll, as the Start-menu shortcut opens it)
$dll = Join-Path $env:ProgramFiles 'Pulso\Pulso.Widget.dll'
function Get-Widget {
    @(Get-Process Pulso.Widget -ErrorAction SilentlyContinue) + @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
        Where-Object { $_.CommandLine -like "*$dll*" } | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue })
}
$w = Get-Widget
if ($w) { $w | ForEach-Object { taskkill.exe /pid $_.Id 2>&1 | Out-Null }; Start-Sleep -Seconds 2 }
Get-Process Pulso.Agent -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Widget | Stop-Process -Force
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Pulso.lnk') -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800
$dir = Join-Path $env:ProgramFiles 'Pulso'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
Write-Host "Pulso desinstalado. Tus sesiones siguen en $env:ProgramData\Pulso"
