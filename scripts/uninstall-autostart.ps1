# Removes the Pulso sign-in task and stops the agent if it is running.
Unregister-ScheduledTask -TaskName 'Pulso' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process Pulso.Agent -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'Inicio automático de Pulso eliminado.'
