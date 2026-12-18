# Publishes UserHop.exe, the one file of a release. It's a console program that asks Windows for no
# console unless a terminal started it; Windows before 11 24H2 ignores that, so UserHop.exe carries
# UserHopW.exe, the same program built as a windowed app, which install adds on such Windows.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$Output = (Join-Path $PSScriptRoot "..\artifacts\$Runtime")
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\UserHop\UserHop.csproj'
$staging = Join-Path $Output 'staging'
$release = Join-Path $Output 'UserHop'

dotnet publish $project -c Release -r $Runtime -p:WindowedCopy=true -o (Join-Path $staging 'windowed')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$compressed = Join-Path $staging 'UserHopW.exe.deflate'
$windowed = [IO.File]::OpenRead((Join-Path $staging 'windowed\UserHop.exe'))
try {
    $file = [IO.File]::Create($compressed)
    $deflate = New-Object IO.Compression.DeflateStream($file, [IO.Compression.CompressionLevel]::Optimal)
    try { $windowed.CopyTo($deflate) } finally { $deflate.Dispose() }
}
finally { $windowed.Dispose() }

dotnet publish $project -c Release -r $Runtime "-p:EmbeddedWindowedCopy=$compressed" -o (Join-Path $staging 'program')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force $release | Out-Null
Get-ChildItem $release -File | Where-Object Name -ne 'UserHop.exe' | Remove-Item
Copy-Item (Join-Path $staging 'program\UserHop.exe') (Join-Path $release 'UserHop.exe') -Force
Write-Host "Release folder: $release"
