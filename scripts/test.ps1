# Runs Pulso's tests against the build in dist\build (the very files that get installed): a copy of that build in a
# temporary folder, with the tests beside it, run through dotnet. Exit code = failures (0: all passed).
# Smart App Control may refuse a freshly compiled test file; that is reported and is not counted as a failure.
param([switch]$NoBuild, [string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$build = Join-Path $root 'dist\build'
if (-not (Test-Path "$build\Pulso.Agent.dll")) { throw "No hay build en $build. Compila antes con scripts\build.cmd" }
if (-not $NoBuild) { & $Dotnet build "$root\agent\Pulso.Tests" -c Release --nologo -v q | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Los tests no compilan' } }
$bin = Join-Path $root 'agent\Pulso.Tests\bin\Release\net10.0-windows\win-x64'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('pulso-tests-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
try {
    Copy-Item "$build\*" $tmp -Recurse
    Copy-Item "$bin\Pulso.Tests.dll", "$bin\Pulso.Tests.deps.json", "$bin\Pulso.Tests.runtimeconfig.json" $tmp
    $out = & $Dotnet (Join-Path $tmp 'Pulso.Tests.dll') 2>&1 | Out-String
    $code = $LASTEXITCODE
    # Only on a user's PC: in CI (GitHub Actions sets CI) tests that did not run are a failure, never a pass.
    if (-not $env:CI -and $out -match '0x800711C7|Control de aplicaciones|Application Control') {
        Write-Warning 'Smart App Control no dejó ejecutar los tests (archivo recién compilado). No cuenta como fallo; prueba otra vez tras recompilar.'
        exit 0
    }
    Write-Host $out
    exit $code
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
