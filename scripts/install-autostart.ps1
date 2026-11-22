# Registers a scheduled task that starts the installed Pulso agent (as administrator, no window) when you sign in.
# Asks for administrator by itself. Undo with scripts\uninstall.cmd (or uninstall-autostart.ps1).
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    return
}
# Only ever the copy in Program Files: a task running as administrator must not point at a user-writable file.
$exe = Join-Path $env:ProgramFiles 'Pulso\Pulso.Agent.exe'
if (-not (Test-Path $exe)) { throw 'Pulso no está instalado. Ejecuta antes scripts\install.cmd' }
$user      = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action    = New-ScheduledTaskAction -Execute $exe -WorkingDirectory (Split-Path $exe)
$trigger   = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings  = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
Register-ScheduledTask -TaskName 'Pulso' -Description 'Pulso: graba el rendimiento de tus sesiones de juego' `
    -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Pulso se iniciará al entrar en Windows. Dashboard: http://127.0.0.1:7461"
