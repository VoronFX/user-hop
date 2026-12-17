# Publishes the release folder: UserHop.exe (windowless; shortcuts and the scheduled task run it)
# and userhop.com (console). The .com name makes "userhop" in a terminal pick the console app.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [string]$Output = (Join-Path $PSScriptRoot "..\artifacts\$Runtime")
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$staging = Join-Path $Output 'staging'
$release = Join-Path $Output 'UserHop'

foreach ($project in 'UserHop', 'UserHop.Cli') {
    dotnet publish (Join-Path $root "src\$project\$project.csproj") -c Release -r $Runtime -o (Join-Path $staging $project)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

New-Item -ItemType Directory -Force $release | Out-Null
Copy-Item (Join-Path $staging 'UserHop\UserHop.exe') (Join-Path $release 'UserHop.exe') -Force
Copy-Item (Join-Path $staging 'UserHop.Cli\UserHop.Cli.exe') (Join-Path $release 'userhop.com') -Force
Write-Host "Release folder: $release"
