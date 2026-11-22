# Downloads PresentMon 2.6.0 (Intel, MIT licence) and verifies its SHA-256 before keeping it.
$ErrorActionPreference = 'Stop'
$url  = 'https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe'
$hash = 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF'
$dir  = Join-Path $PSScriptRoot '..\agent\tools\presentmon'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$tmp  = Join-Path $dir 'PresentMon.download'
Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing
$got = (Get-FileHash -Algorithm SHA256 $tmp).Hash
if ($got -ne $hash) { Remove-Item $tmp; throw "SHA-256 mismatch: $got" }
Move-Item -Force $tmp (Join-Path $dir 'PresentMon.exe')
Write-Host 'PresentMon 2.6.0 OK (SHA-256 verified)'
