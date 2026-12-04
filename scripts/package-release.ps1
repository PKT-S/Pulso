# Packs the build in dist\build (compiled and tested by build.ps1) into the ZIP that GitHub Releases offers for download:
#   dist\Pulso-<version>-win-x64.zip   that version
#   dist\Pulso-win-x64.zip             the same file under a fixed name, for .../releases/latest/download/Pulso-win-x64.zip
#   dist\SHA256SUMS.txt                the SHA-256 of both
# Inside, the same layout as the repository (dist\build and scripts\), so install.cmd installs it as it is: no .NET SDK
# and no compiling. dist\release.txt tells install.ps1 it is a prebuilt release.
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$build = Join-Path $root 'dist\build'
if (-not (Test-Path (Join-Path $root 'dist\build.ok'))) { throw 'No hay un build probado en dist\build: ejecuta antes scripts\build.ps1' }
if ($Version -notmatch '^v\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') { throw "Versión no válida: $Version (se espera vX.Y.Z)" }

$stage = Join-Path $root 'dist\release\Pulso'
if (Test-Path (Split-Path $stage)) { Remove-Item (Split-Path $stage) -Recurse -Force }
New-Item -ItemType Directory -Force -Path "$stage\dist", "$stage\scripts", "$stage\licenses" | Out-Null

Copy-Item $build "$stage\dist\build" -Recurse
Copy-Item (Join-Path $root 'dist\build.ok') "$stage\dist\build.ok"
# Only what installs, opens and removes Pulso: building and testing need the source, which the ZIP does not carry.
Get-ChildItem (Join-Path $root 'scripts') -File |
    Where-Object { $_.Name -notmatch '^(build|test|get-presentmon|package-release)\.' } |
    Copy-Item -Destination "$stage\scripts"
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'README.md') $stage
Copy-Item (Join-Path $root 'licenses\*') "$stage\licenses"

$commit = (git -C $root rev-parse HEAD 2>$null)
Set-Content "$stage\dist\release.txt" -Encoding ascii -Value @(
    "version=$Version"
    "commit=$commit"
    "built=$((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))"
)
# One double click from the top of the ZIP. Like the .cmd files in scripts\: UTF-8 without BOM (cmd.exe would read a
# BOM as part of the first command) and CRLF, and a clear message when opened from inside the ZIP.
$cmd = @(
    '@echo off'
    'chcp 65001 >nul'
    'rem Installs this prebuilt Pulso (scripts\install.cmd): no .NET SDK, no compiling.'
    'if not exist "%~dp0scripts\install.cmd" ('
    '  echo.'
    '  echo   Pulso no está descomprimido.'
    '  echo.'
    '  echo   Has abierto este archivo desde dentro del ZIP. Primero descomprímelo:'
    '  echo   clic derecho en el ZIP ^> «Extraer todo...», y después abre «Instalar Pulso.cmd»'
    '  echo   desde la carpeta descomprimida.'
    '  echo.'
    '  pause'
    '  exit /b 1'
    ')'
    'call "%~dp0scripts\install.cmd"'
)
[IO.File]::WriteAllText("$stage\Instalar Pulso.cmd", ($cmd -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding $false))

$zip = Join-Path $root "dist\Pulso-$Version-win-x64.zip"
$latest = Join-Path $root 'dist\Pulso-win-x64.zip'
Remove-Item $zip, $latest -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# Entry by entry with '/' (the ZIP standard): Windows PowerShell's ZipFile.CreateFromDirectory writes '\', which other
# unzip tools read as part of the file name.
$base = Split-Path $stage
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($f in Get-ChildItem $stage -Recurse -File) {
        $name = $f.FullName.Substring($base.Length + 1).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $name, [IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $archive.Dispose() }
Copy-Item $zip $latest

$sums = foreach ($f in $zip, $latest) { '{0}  {1}' -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLower(), (Split-Path $f -Leaf) }
Set-Content (Join-Path $root 'dist\SHA256SUMS.txt') -Encoding ascii -Value $sums
Write-Host "Listo: $zip"
$sums | ForEach-Object { Write-Host $_ }
