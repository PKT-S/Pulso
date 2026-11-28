# Installs (or updates) Pulso in Program Files, the only place it is allowed to run as administrator:
# ordinary users cannot write there, so no other program can swap its files for its own code.
# Asks for administrator by itself. Data stays in %ProgramData%\Pulso (readable by administrators only).
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    return
}

$src = Resolve-Path (Join-Path $PSScriptRoot '..\dist\build')
$dst = Join-Path $env:ProgramFiles 'Pulso'
if (-not (Test-Path "$src\Pulso.Agent.exe")) { throw "No hay build en $src. Compila antes con scripts\build.cmd" }

# PresentMon: the exact 2.6.0 binary, signed by Intel, or nothing.
$pm = "$src\tools\PresentMon.exe"
$hash = (Get-FileHash $pm -Algorithm SHA256).Hash
if ($hash -ne 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF') { throw "PresentMon.exe no coincide con el SHA-256 esperado ($hash)" }
$sig = Get-AuthenticodeSignature $pm
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Intel Corporation') { throw 'PresentMon.exe no tiene una firma válida de Intel' }

# The widget first asked to close (WM_CLOSE): it gives back the strip of screen it may be keeping for itself.
if (Get-Process Pulso.Widget -ErrorAction SilentlyContinue) { taskkill.exe /im Pulso.Widget.exe 2>&1 | Out-Null; Start-Sleep -Seconds 2 }
Get-Process Pulso.Agent, Pulso.Widget -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
# Data only (no ACLs copied): the folder inherits Program Files' permissions (administrators write, users read).
robocopy $src $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy falló ($LASTEXITCODE)" }

# "Pulso" in the Start menu (all users: a folder only administrators can change, so nothing else can repoint it).
# It opens the widget as the normal user; the widget starts the agent itself, through Windows' permission prompt.
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Pulso.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dst 'Pulso.Widget.exe'
$s.Arguments = '--start-agent'
$s.WorkingDirectory = $dst
$s.IconLocation = (Join-Path $dst 'Pulso.ico') + ',0'
$s.Description = 'Rendimiento de tus partidas: FPS, tirones, temperaturas y ping'
$s.Save()
[Runtime.InteropServices.Marshal]::ReleaseComObject($sh) | Out-Null

# An existing sign-in task is repointed at the installed copy.
if (Get-ScheduledTask -TaskName 'Pulso' -ErrorAction SilentlyContinue) { & "$PSScriptRoot\install-autostart.ps1" }
Write-Host "Pulso instalado en $dst. Búscalo como «Pulso» en el menú Inicio (o arráncalo con scripts\start-pulso.cmd)"
