# Installs (or updates) Pulso with one double click on install.cmd:
#   1. .NET 10: if the SDK is missing, offers to install it (winget, Microsoft's own signed package). A prebuilt release
#      (the ZIP from GitHub Releases, made by package-release.ps1) only needs the .NET 10 runtimes, not the SDK.
#   2. Compiles Pulso and runs its tests, as the normal user, when there is no tested build newer than the source.
#      A release is already compiled and tested: it skips this step.
#   3. Asks for administrator only to copy it to Program Files, the only place it is allowed to run as administrator:
#      ordinary users cannot write there, so no other program can swap its files for its own code.
#   4. Opens it.
# Data stays in %ProgramData%\Pulso (readable by administrators only).
# -Copy (and -Autostart) is the elevated step 3, which this script starts itself.
# -Copy -Update is the one-click update: the agent (already administrator) runs the install.ps1 of the release it has
# downloaded and checked (Updater.cs), with no window. It waits for the agent to stop, keeps a copy of the installed
# version, opens Pulso again and puts the copy back if the copy fails or the new agent does not answer. What happened
# goes to %ProgramData%\Pulso\update\update.log, and how it ended to resultado.txt, which the widget shows.
param([switch]$Copy, [switch]$Autostart, [switch]$Update)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$src = Join-Path $root 'dist\build'
$dst = Join-Path $env:ProgramFiles 'Pulso'
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Pulso.lnk'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
$admin = $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
# A prebuilt release (scripts\package-release.ps1, downloaded from GitHub Releases): compiled and tested by GitHub
# Actions, without the source.
$release = Test-Path (Join-Path $root 'dist\release.txt')

function Step([string]$text) { Write-Host ''; Write-Host $text -ForegroundColor Cyan }
function Ask([string]$question) { (Read-Host "$question (S/N)") -match '^\s*[sSyY]' }

# A build compiled and tested (dist\build.ok) after the last change to the source.
function Test-BuildFresh {
    $ok = Join-Path $root 'dist\build.ok'
    if (-not (Test-Path $ok) -or -not (Test-Path "$src\Pulso.Agent.exe") -or -not (Test-Path "$src\Pulso.Widget.dll")) { return $false }
    if ($release) { return $true }   # no source to compare with: the release is the tested build
    $built = (Get-Item $ok).LastWriteTimeUtc
    $newer = Get-ChildItem (Join-Path $root 'agent') -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|tools)\\' -and $_.LastWriteTimeUtc -gt $built } | Select-Object -First 1
    return -not $newer
}

# dotnet.exe, also right after installing it (this window's PATH is from before).
function Find-Dotnet {
    $c = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    $p = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $p) { return $p }
    return $null
}
function Test-Sdk10([string]$dotnet) { $dotnet -and ((& $dotnet --list-sdks 2>$null) -match '^10\.') }
# The dotnet.exe Pulso is opened with (the Start-menu shortcut, start-pulso.ps1): the x64 one in Program Files, since
# Pulso and its native dependencies are x64 only. On Windows on ARM the x64 .NET installs into dotnet\x64.
function Get-LaunchDotnet {
    $arm = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [Runtime.InteropServices.Architecture]::Arm64
    if ($arm) { return Join-Path $env:ProgramFiles 'dotnet\x64\dotnet.exe' }
    return Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
}
# What Pulso runs on, checked on that same dotnet.exe (not the first one on the PATH, which may be another install):
# the agent needs ASP.NET Core 10, the widget the Windows Desktop runtime 10.
function Test-Runtime10 {
    $dotnet = Get-LaunchDotnet
    if (-not (Test-Path $dotnet)) { return $false }
    $runtimes = & $dotnet --list-runtimes 2>$null
    return [bool](($runtimes -match '^Microsoft\.WindowsDesktop\.App 10\.') -and ($runtimes -match '^Microsoft\.AspNetCore\.App 10\.'))
}

# ---------------------------------------------------------------- step 3, as administrator
function Install-Copy {
    if (-not (Test-Path "$src\Pulso.Agent.exe")) { throw "No hay build en $src" }

    # PresentMon: the exact 2.6.0 binary, signed by Intel, or nothing.
    $pm = "$src\tools\PresentMon.exe"
    $hash = (Get-FileHash $pm -Algorithm SHA256).Hash
    if ($hash -ne 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF') { throw "PresentMon.exe no coincide con el SHA-256 esperado ($hash)" }
    $sig = Get-AuthenticodeSignature $pm
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Intel Corporation') { throw 'PresentMon.exe no tiene una firma válida de Intel' }

    # The widget is opened through Microsoft's signed hosts (see the shortcut below): conhost.exe --headless keeps the
    # console hidden and dotnet.exe runs Pulso.Widget.dll. Smart App Control judges an unsigned exe by cloud reputation,
    # and one that only runs on this PC can be blocked any day (it blocked Pulso.Widget.exe on 2026-11-30); the hosts
    # are signed and the DLL is still judged on its own. The agent stays Pulso.Agent.exe, which the widget checks for.
    $dotnet = Get-LaunchDotnet
    if (-not (Test-Path $dotnet)) { throw "No está ${dotnet}: instala .NET 10 (x64) y vuelve a abrir install.cmd" }
    $conhost = Join-Path $env:SystemRoot 'System32\conhost.exe'
    foreach ($h in $dotnet, $conhost) {
        $sig = Get-AuthenticodeSignature $h
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "$h no tiene una firma válida de Microsoft" }
    }
    # The open widget: Pulso.Widget.exe, or dotnet.exe running the installed Pulso.Widget.dll.
    function Get-Widget {
        @(Get-Process Pulso.Widget -ErrorAction SilentlyContinue) + @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
            Where-Object { $_.CommandLine -like "*$dst\Pulso.Widget.dll*" } | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue })
    }
    # The widget first asked to close (WM_CLOSE): it gives back the strip of screen it may be keeping for itself.
    $w = Get-Widget
    if ($w) { $w | ForEach-Object { taskkill.exe /pid $_.Id 2>&1 | Out-Null }; Start-Sleep -Seconds 2 }
    # Updating, the agent stops by itself once it has started this script (it saves the session it may be recording).
    if ($Update) { Wait-Process -Name Pulso.Agent -Timeout 20 -ErrorAction SilentlyContinue }
    Get-Process Pulso.Agent -ErrorAction SilentlyContinue | Stop-Process -Force
    Get-Widget | Stop-Process -Force
    Start-Sleep -Milliseconds 800
    # Updating, a copy of the version installed now, to put back if the copy below fails halfway (the agent's folder,
    # administrators only).
    $backup = Join-Path $env:ProgramData 'Pulso\update\anterior'
    if ($Update -and (Test-Path "$dst\Pulso.Agent.exe")) {
        robocopy $dst $backup /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "No se pudo guardar una copia de la versión instalada (robocopy $LASTEXITCODE)" }
    }
    # Data only (no ACLs copied): the folder inherits Program Files' permissions (administrators write, users read).
    robocopy $src $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) {
        $code = $LASTEXITCODE
        if ($Update -and (Test-Path "$backup\Pulso.Agent.exe")) {
            robocopy $backup $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
            throw "robocopy falló ($code); se ha vuelto a la versión anterior"
        }
        throw "robocopy falló ($code)"
    }
    # A release unzipped by Explorer carries the "downloaded from the internet" mark on every file, and robocopy keeps
    # it. Once installed it is the same as a build compiled here, which has no mark (PresentMon was checked above).
    if ($release) { Get-ChildItem $dst -Recurse -File | Unblock-File }
    # Which release is installed, for the widget's «hay una versión nueva» (Updates.cs). A copy compiled from the source
    # has none (robocopy /MIR above has removed an older one), and is never told to update.
    if ($release) { Copy-Item (Join-Path $root 'dist\release.txt') (Join-Path $dst 'release.txt') -Force }

    # "Pulso" in the Start menu (all users: a folder only administrators can change, so nothing else can repoint it).
    # It opens the widget as the normal user; the widget starts the agent itself, through Windows' permission prompt.
    $sh = New-Object -ComObject WScript.Shell
    $s = $sh.CreateShortcut($lnk)
    $s.TargetPath = $conhost
    $s.Arguments = "--headless `"$dotnet`" `"$(Join-Path $dst 'Pulso.Widget.dll')`" --start-agent"
    $s.WorkingDirectory = $dst
    $s.IconLocation = (Join-Path $dst 'Pulso.ico') + ',0'
    $s.Description = 'Rendimiento de tus partidas: FPS, tirones, temperaturas y ping'
    $s.Save()
    [Runtime.InteropServices.Marshal]::ReleaseComObject($sh) | Out-Null

    # The sign-in task: created if asked for, repointed at the installed copy if it exists. Either way it starts the
    # agent now, so opening Pulso afterwards needs no second permission prompt.
    if ($Autostart -or (Get-ScheduledTask -TaskName 'Pulso' -ErrorAction SilentlyContinue)) {
        & "$PSScriptRoot\install-autostart.ps1" | Out-Null
        Start-ScheduledTask -TaskName 'Pulso'
    }
}

# After an update, done or not: the agent starts again, with no prompt. True if it answers: its pipe within 30 s, and
# still there 10 s later (a version Smart App Control blocks, or that fails as it starts, never gets that far).
function Start-Agent {
    if (-not (Get-Process Pulso.Agent -ErrorAction SilentlyContinue)) {
        if (Get-ScheduledTask -TaskName 'Pulso' -ErrorAction SilentlyContinue) { Start-ScheduledTask -TaskName 'Pulso' }
        else { Start-Process (Join-Path $dst 'Pulso.Agent.exe') -WorkingDirectory $dst }
    }
    for ($i = 0; $i -lt 60 -and -not (Test-Path '\\.\pipe\Pulso.Agent'); $i++) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-Path '\\.\pipe\Pulso.Agent')) { return $false }
    Start-Sleep -Seconds 10
    return [bool]((Get-Process Pulso.Agent -ErrorAction SilentlyContinue) -and (Test-Path '\\.\pipe\Pulso.Agent'))
}

# The widget, only once the agent listens (otherwise it would start one itself, with Windows' permission prompt), and
# through Explorer, which opens it as the signed-in user, never as administrator.
function Open-Widget {
    if (Test-Path $lnk) { Start-Process (Join-Path $env:SystemRoot 'explorer.exe') -ArgumentList "`"$lnk`"" }
}

function Get-Version([string]$file) {
    (Get-Content $file -ErrorAction SilentlyContinue | Where-Object { $_ -like 'version=*' } | Select-Object -First 1) -replace '^version=', ''
}

if ($Copy -and $Update) {
    $dir = Join-Path $env:ProgramData 'Pulso\update'
    $log = Join-Path $dir 'update.log'
    $backup = Join-Path $dir 'anterior'
    function Log([string]$text) { Add-Content -Path $log -Encoding UTF8 -Value "$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) $text" }
    # How it ended, for the widget (Updater.cs reads it): ok, rolledback (the new one did not start, the old one is
    # back) or failed (nothing changed); text says why, in words.
    function Result([string]$result, [string]$text) {
        Set-Content -Path (Join-Path $dir 'resultado.txt') -Encoding UTF8 -Value @(
            "version=$version", "from=$from", "when=$((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))", "result=$result", "text=$($text -replace '[\r\n]+', ' ')")
    }
    $version = Get-Version (Join-Path $root 'dist\release.txt')
    $from = Get-Version (Join-Path $dst 'release.txt')
    Log "Actualizando de $from a $version"
    $code = 0
    $installed = $false
    try { Install-Copy; $installed = $true; Log 'Copiada' }
    catch { $why = $_.Exception.Message; Log "No se pudo instalar: $why" }
    try {
        if (-not $installed) {
            $null = Start-Agent
            Result 'failed' "No se pudo instalar la ${version}: $why"
            $code = 1
        }
        elseif (Start-Agent) { Log 'El agente nuevo responde'; Result 'ok' '' }
        elseif (Test-Path "$backup\Pulso.Agent.exe") {
            Log 'El agente nuevo no responde: vuelvo a la versión anterior'
            Get-Process Pulso.Agent -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Milliseconds 800
            robocopy $backup $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
            $back = $LASTEXITCODE -lt 8
            Log $(if ($back) { "Vuelta a la $from" } else { "No se pudo volver a la anterior (robocopy $LASTEXITCODE)" })
            $null = Start-Agent
            Result $(if ($back) { 'rolledback' } else { 'failed' }) $(if ($back) { "La $version no arrancó en este PC y se ha vuelto a la $from." }
                                                                      else { "La $version no arrancó en este PC y no se pudo volver a la ${from}: instálala a mano." })
            $code = 2
        }
        else { Log 'El agente nuevo no responde'; Result 'failed' "La $version no arrancó en este PC."; $code = 2 }
        Open-Widget
    }
    catch { Log "No se pudo volver a abrir Pulso: $($_.Exception.Message)" }
    Remove-Item $backup -Recurse -Force -ErrorAction SilentlyContinue
    exit $code
}

if ($Copy) {
    # The elevated window closes by itself when done: on an error it waits, so it can be read.
    try { Install-Copy; exit 0 }
    catch { Write-Host "No se pudo instalar: $($_.Exception.Message)" -ForegroundColor Red; Read-Host 'Pulsa Intro para cerrar'; exit 1 }
}

Write-Host 'Instalando Pulso' -ForegroundColor Cyan

# Run as administrator from the start (right click > Run as administrator): compiling as administrator would write
# administrator-owned files into the user's folder, so this only installs a build that is already compiled and tested.
if ($admin) {
    if ($release -and -not (Test-BuildFresh)) {
        Write-Host 'Faltan archivos en esta copia de Pulso. Vuelve a descargar el ZIP y descomprímelo entero.' -ForegroundColor Red
        exit 1
    }
    if (-not (Test-BuildFresh)) {
        Write-Host 'Abre install.cmd con doble clic normal, sin «Ejecutar como administrador»: Pulso se compila con tu usuario y solo pide permiso de administrador para copiarse.' -ForegroundColor Yellow
        exit 1
    }
    # This window does not install .NET: without the .NET 10 runtimes Pulso would be installed but would not open.
    if (-not (Test-Runtime10)) {
        Write-Host 'Faltan los runtimes de .NET 10 (x64) con los que se abre Pulso. Abre «Instalar Pulso.cmd» (o install.cmd) con doble clic normal, sin «Ejecutar como administrador»: te ofrecerá instalarlos.' -ForegroundColor Yellow
        exit 1
    }
    Step 'Instalando en Program Files…'
    Install-Copy
}
else {
    # ------------------------------------------------------------ step 1: .NET 10
    Step '1/3  Comprobando .NET 10…'
    # A release only runs Pulso: the two .NET 10 runtimes are enough. From the source it is compiled: the SDK.
    if ($release) {
        $need = 'Pulso necesita .NET 10 de Microsoft (gratuito) para funcionar: .NET Desktop Runtime y ASP.NET Core Runtime.'
        $packages = 'Microsoft.DotNet.DesktopRuntime.10', 'Microsoft.DotNet.AspNetCore.10'
        $manual = 'el «.NET Desktop Runtime» y el «ASP.NET Core Runtime» para Windows x64'
        $hasDotnet = { param($d) Test-Runtime10 }
    }
    else {
        $need = 'Pulso necesita .NET 10 de Microsoft (gratuito) para compilarse y funcionar.'
        $packages = @('Microsoft.DotNet.SDK.10')
        $manual = 'el «SDK» para Windows x64'
        # The SDK compiles it; the runtimes of the dotnet.exe it is opened with run it (the SDK installs both).
        $hasDotnet = { param($d) (Test-Sdk10 $d) -and (Test-Runtime10) }
    }
    $dotnet = Find-Dotnet
    if (-not (& $hasDotnet $dotnet)) {
        Write-Host $need
        if (-not (Ask '¿Lo instalo ahora?')) {
            Write-Host 'Sin .NET 10 no se puede instalar Pulso. Puedes descargarlo de https://dotnet.microsoft.com/download/dotnet/10.0 y volver a abrir install.cmd.'
            exit 1
        }
        if (Get-Command winget -ErrorAction SilentlyContinue) {
            # Microsoft's own packages (signed by Microsoft); Windows asks for permission to install them. Always x64,
            # like Pulso: winget would otherwise pick the machine's architecture (arm64 on Windows on ARM).
            Write-Host 'Instalando .NET 10 (unos minutos; Windows pedirá permiso)…'
            foreach ($id in $packages) {
                winget install --id $id --exact --architecture x64 --source winget --accept-package-agreements --accept-source-agreements --disable-interactivity
            }
        }
        else {
            Start-Process 'https://dotnet.microsoft.com/download/dotnet/10.0'
            Write-Host "Se ha abierto la página de .NET 10: descarga e instala $manual y vuelve a abrir install.cmd."
            exit 1
        }
        $dotnet = Find-Dotnet
        if (-not (& $hasDotnet $dotnet)) {
            Write-Host 'No se ha podido instalar .NET 10. Descárgalo de https://dotnet.microsoft.com/download/dotnet/10.0 y vuelve a abrir install.cmd.' -ForegroundColor Red
            exit 1
        }
    }
    Write-Host '.NET 10 listo.'

    # Optional: PawnIO, the driver the agent reads the CPU's temperature, clock and power (and the board's fans)
    # through. Without it those show as «—» and everything else works. Pinned to the version Pulso is tested with,
    # through winget (the package's own signed installer); Windows asks for permission to install a driver.
    $pawnVersion = '2.2.0'
    if (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO')) {
        Write-Host ''
        Write-Host 'Opcional: PawnIO es el driver con el que Pulso lee la temperatura, el reloj y el consumo de la CPU'
        Write-Host 'y los ventiladores de la placa. Sin él esos datos salen como «—»; todo lo demás funciona.'
        if (Ask "¿Instalo PawnIO $pawnVersion?") {
            if (Get-Command winget -ErrorAction SilentlyContinue) {
                Write-Host 'Instalando PawnIO (Windows pedirá permiso)…'
                winget install --id namazso.PawnIO --exact --version $pawnVersion --source winget --accept-package-agreements --accept-source-agreements --disable-interactivity
                if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO') { Write-Host 'PawnIO instalado.' }
                else { Write-Host 'PawnIO no se instaló; puedes hacerlo luego desde https://pawnio.eu. Sigo sin él.' -ForegroundColor Yellow }
            }
            else {
                Start-Process 'https://pawnio.eu'
                Write-Host 'Se ha abierto la página de PawnIO: instálalo cuando quieras (Pulso lo detecta solo). Sigo sin él.'
            }
        }
    }

    # ------------------------------------------------------------ step 2: compile and test
    if (Test-BuildFresh) {
        if ($release) { Step '2/3  Pulso ya viene compilado y probado (versión descargada).' }
        else { Step '2/3  Pulso ya está compilado y al día.' }
    }
    elseif ($release) {
        Write-Host 'Faltan archivos en esta copia de Pulso. Vuelve a descargar el ZIP y descomprímelo entero.' -ForegroundColor Red
        exit 1
    }
    else {
        Step '2/3  Compilando Pulso y pasando sus pruebas (unos minutos la primera vez)…'
        try { & "$PSScriptRoot\build.ps1" -Dotnet $dotnet }
        catch { Write-Host "No se pudo compilar: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
    }

    # ------------------------------------------------------------ step 3: copy, as administrator
    Step '3/3  Instalando en Program Files (Windows pedirá permiso)…'
    $auto = $false
    if (-not (Get-ScheduledTask -TaskName 'Pulso' -ErrorAction SilentlyContinue)) {
        $auto = Ask '¿Quieres que Pulso grabe tus partidas desde que entras en Windows, sin pedir permiso cada vez?'
    }
    $argv = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Copy')
    if ($auto) { $argv += '-Autostart' }
    try { $p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList $argv }
    catch {
        Write-Host 'Sin permiso de administrador no se puede instalar. Vuelve a abrir install.cmd cuando quieras.' -ForegroundColor Yellow
        exit 1
    }
    if ($p.ExitCode -ne 0) { Write-Host 'La instalación no terminó (el motivo salía en la otra ventana).' -ForegroundColor Red; exit 1 }
}

# Opened as the normal user only (never from an administrator window, which would start the widget elevated).
if ($admin) { Step 'Pulso está instalado. Ábrelo como «Pulso» desde el menú Inicio.'; exit 0 }
Step 'Pulso está instalado. Abriéndolo…'
Write-Host 'La próxima vez búscalo como «Pulso» en el menú Inicio. Si Windows pide permiso para Pulso.Agent.exe, acéptalo: lo necesita para leer temperaturas y el ping del juego.'
Start-Process $lnk
