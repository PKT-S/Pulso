# Builds, tests and packages a release on this PC, the same ZIP the Release workflow makes, for when GitHub Actions is
# not available. With -Publish it also creates the GitHub release through the REST API (no GitHub CLI needed).
#
#   scripts\release-local.ps1 -Version v1.2.3             build + tests + ZIP in dist\, and how to upload it by hand
#   scripts\release-local.ps1 -Version v1.2.3 -Publish    and create the release with the three files
#
# The tag must already exist and point at the commit checked out (git tag v1.2.3; git push origin v1.2.3), with no
# uncommitted changes, so the ZIP is exactly that commit. If the Release workflow is still active, pushing the tag
# already publishes: use this script only when it is not.
# The token comes from $env:GITHUB_TOKEN or, if that is empty, from Git Credential Manager (the same login git push
# uses). It is only sent to api.github.com and uploads.github.com, and never printed.
# A release made here has no build provenance attestation (only GitHub Actions can sign one): SHA256SUMS.txt only.
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Publish,
    [switch]$Yes,          # with -Publish: do not ask before publishing
    [string]$Repo          # owner/name; by default, the one of the remote "origin"
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$stableTag = '^v\d+\.\d+\.\d+$'

function Assert-Checkout {
    if ($Version -notmatch '^v\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') { throw "Versión no válida: $Version (se espera vX.Y.Z)" }
    if (git -C $root status --porcelain) { throw 'Hay cambios sin confirmar: haz commit (o descártalos) antes de empaquetar.' }
    $tagCommit = git -C $root rev-parse --verify --quiet "refs/tags/$Version^{commit}"
    if (-not $tagCommit) { throw "No existe la etiqueta ${Version}: git tag $Version; git push origin $Version" }
    if ($tagCommit -ne (git -C $root rev-parse HEAD)) { throw "La etiqueta $Version no apunta al commit actual: git checkout $Version" }
}

function Get-RepoName {
    if ($Repo) { return $Repo }
    $url = git -C $root remote get-url origin
    if ($url -notmatch 'github\.com[/:]([^/]+)/(.+?)(\.git)?/?$') { throw "El remoto origin no es de GitHub ($url): usa -Repo dueño/nombre" }
    "$($Matches[1])/$($Matches[2])"
}

function Get-GitHubToken {
    if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }
    # Git Credential Manager answers with the stored login for github.com (it may open its sign-in window).
    $answer = "protocol=https`nhost=github.com`n`n" | git credential fill 2>$null
    $line = $answer | Where-Object { $_ -like 'password=*' } | Select-Object -First 1
    if (-not $line) { throw 'No hay credenciales de GitHub: inicia sesión con git push o define $env:GITHUB_TOKEN' }
    $line.Substring(9)
}

function Invoke-GitHub([string]$Method, [string]$Uri, $Body, [string]$InFile, [string]$ContentType = 'application/json') {
    $params = @{ Method = $Method; Uri = $Uri; ContentType = $ContentType; Headers = @{
            Authorization          = "Bearer $script:token"
            Accept                 = 'application/vnd.github+json'
            'X-GitHub-Api-Version' = '2022-11-28'
            'User-Agent'           = 'Pulso-release-local'
        }
    }
    if ($null -ne $Body) { $params.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Compress)) }
    if ($InFile) { $params.InFile = $InFile }
    Invoke-RestMethod @params
}

# "latest" only moves forward, as in the workflow: a patch to an older line does not take it.
function Test-NewerStable([string]$Api) {
    $releases = Invoke-GitHub GET "$Api/releases?per_page=100"
    $newer = @($releases | Where-Object {
            -not $_.draft -and -not $_.prerelease -and $_.tag_name -match $stableTag -and
            [version]$_.tag_name.Substring(1) -gt [version]$Version.Substring(1)
        })
    $newer.Count -gt 0
}

function Publish-Release([string]$RepoName, [string[]]$Assets) {
    $api = "https://api.github.com/repos/$RepoName"
    $script:token = Get-GitHubToken
    $existing = try { Invoke-GitHub GET "$api/releases/tags/$Version" }
    catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $null } else { throw } }
    if ($existing) { throw "Ya existe la release $Version en ${RepoName}: $($existing.html_url)" }

    $prerelease = $Version -notmatch $stableTag
    $latest = -not $prerelease -and -not (Test-NewerStable $api)
    $kind = if ($prerelease) { 'pre-release' } elseif ($latest) { 'latest' } else { 'versión normal, sin ser latest' }
    if (-not $Yes) {
        $ok = Read-Host "¿Publicar Pulso $Version en $RepoName ($kind)? [s/N]"
        if ($ok -notmatch '^[sS]') { Write-Host 'No se ha publicado nada.'; return }
    }

    # As a draft first: nobody sees a release with half its files if an upload fails.
    $release = Invoke-GitHub POST "$api/releases" @{
        tag_name = $Version; name = "Pulso $Version"; generate_release_notes = $true; draft = $true; prerelease = $prerelease
    }
    try {
        $uploadBase = $release.upload_url -replace '\{.*$', ''
        foreach ($file in $Assets) {
            $name = Split-Path $file -Leaf
            $type = if ($name -like '*.zip') { 'application/zip' } else { 'text/plain' }
            Write-Host "Subiendo $name..."
            [void](Invoke-GitHub POST "${uploadBase}?name=$([uri]::EscapeDataString($name))" $null $file $type)
        }
        $done = Invoke-GitHub PATCH "$api/releases/$($release.id)" @{ draft = $false; make_latest = "$latest".ToLower() }
    }
    catch {
        Write-Warning "Falló la publicación; se borra el borrador: $($_.Exception.Message)"
        try { [void](Invoke-GitHub DELETE "$api/releases/$($release.id)") } catch { Write-Warning "Bórralo a mano: $($release.html_url)" }
        throw
    }
    Write-Host "Publicada: $($done.html_url)"
}

Assert-Checkout
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12   # Windows PowerShell 5.1
# As in GitHub Actions: tests that Smart App Control did not let run are a failure, never a pass (scripts\test.ps1).
$env:CI = 'true'
& "$PSScriptRoot\build.ps1"
& "$PSScriptRoot\package-release.ps1" -Version $Version
$assets = @("dist\Pulso-$Version-win-x64.zip", 'dist\Pulso-win-x64.zip', 'dist\SHA256SUMS.txt') | ForEach-Object { Join-Path $root $_ }
$repoName = Get-RepoName

if ($Publish) { Publish-Release $repoName $assets; return }
$pre = if ($Version -notmatch $stableTag) { ' Marca "Set as a pre-release".' } else { '' }
Write-Host @"

Para publicarla a mano: https://github.com/$repoName/releases/new
  Etiqueta $Version, título "Pulso $Version", "Generate release notes".$pre
  Adjunta estos tres archivos:
$($assets | ForEach-Object { "    $_" } | Out-String)O publícala desde aquí: scripts\release-local.ps1 -Version $Version -Publish
"@
