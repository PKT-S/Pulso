# Starts the installed Pulso agent as administrator and opens the dashboard.
# Administrator is needed for: CPU temperature and power (PawnIO driver) and finding the game server
# from the game's UDP traffic (ETW). It only runs elevated from Program Files (see scripts\install.cmd).
$ErrorActionPreference = 'Stop'
$exe = Join-Path $env:ProgramFiles 'Pulso\Pulso.Agent.exe'
if (-not (Test-Path $exe)) { throw 'Pulso no está instalado. Ejecuta antes scripts\install.cmd' }
if (-not (Get-Process Pulso.Agent -ErrorAction SilentlyContinue)) {
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -Verb RunAs
    $deadline = (Get-Date).AddSeconds(20)
    do { Start-Sleep -Milliseconds 500
         try { Invoke-RestMethod http://127.0.0.1:7461/api/status -TimeoutSec 1 | Out-Null; $ok = $true } catch { $ok = $false }
    } until ($ok -or (Get-Date) -gt $deadline)
    if (-not $ok) { Write-Warning "El agente no responde. Mira $env:ProgramData\Pulso\agent.log (como administrador)." }
}
Start-Process 'http://127.0.0.1:7461'
