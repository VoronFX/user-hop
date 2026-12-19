# Builds UserHopSignIn.dll, the credential provider for automatic sign-in, with the Visual Studio C++ build
# tools that NativeAOT already needs. LogonUI loads it, so it's built for the same processor as Windows.
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [Parameter(Mandatory)]
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'src\UserHop.SignIn'
$version = (dotnet msbuild (Join-Path $root 'src\UserHop\UserHop.csproj') -getProperty:Version).Trim()
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "Unexpected version '$version'" }
$numbers = "$($Matches[1]),$($Matches[2]),$($Matches[3]),0"

$tools = @('Microsoft.VisualStudio.Component.VC.Tools.x86.x64') + @(if ($Runtime -eq 'win-arm64') { 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' })
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = & $vswhere -latest -products * -requires $tools -property installationPath
if (-not $visualStudio) { throw "The Visual Studio C++ build tools for $Runtime are missing ($($tools -join ', '))." }
$vcvars = Join-Path $visualStudio 'VC\Auxiliary\Build\vcvarsall.bat'
$arch = if ($Runtime -eq 'win-arm64') { 'x64_arm64' } else { 'x64' }
$cetCompat = if ($Runtime -eq 'win-x64') { '/CETCOMPAT' } else { '' }

$objects = Join-Path $Output 'obj'
New-Item -ItemType Directory -Force $objects | Out-Null
$dll = Join-Path $Output 'UserHopSignIn.dll'
$commands = @(
    # vcvarsall's harmless warnings go to stderr, which Windows PowerShell would treat as failure.
    "(call `"$vcvars`" $arch >nul 2>&1 || (echo vcvarsall.bat $arch failed & exit /b 1))"
    "rc /nologo /dVERSION_NUMBERS=$numbers /dVERSION_TEXT=\`"$version\`" /fo `"$objects\SignIn.res`" `"$source\SignIn.rc`""
    "cl /nologo /std:c++17 /O2 /MT /W4 /WX /EHsc /GS /sdl /guard:cf /DUNICODE /D_UNICODE /Fo`"$objects\\`" `"$source\SignIn.cpp`" `"$objects\SignIn.res`" /LD /link /DEF:`"$source\SignIn.def`" /OUT:`"$dll`" /IMPLIB:`"$objects\SignIn.lib`" /DYNAMICBASE /NXCOMPAT /GUARD:CF $cetCompat kernel32.lib advapi32.lib ole32.lib secur32.lib"
)
cmd /c ($commands -join ' && ')
if ($LASTEXITCODE -ne 0) { throw "Building UserHopSignIn.dll failed with exit code $LASTEXITCODE" }
Write-Host "Built $dll"
