# Runs one integration suite inside the test VM. Invoke-VmTests.ps1 starts it as a scheduled task in the
# administrator's session, after writing the suite's arguments to <Suite>.json in a folder only
# administrators can read; this deletes the file once read. Leaves <Suite>.log and <Suite>.exit there.
param([Parameter(Mandatory)][string]$Suite, [Parameter(Mandatory)][string]$RunFolder)

Start-Transcript -Path (Join-Path $RunFolder "$Suite.log") -Force | Out-Null
$code = 1
try {
    $settingsFile = Join-Path $RunFolder "$Suite.json"
    $settings = Get-Content $settingsFile -Raw | ConvertFrom-Json
    Remove-Item $settingsFile
    $arguments = @{}
    foreach ($setting in $settings.PSObject.Properties) {
        $arguments[$setting.Name] = if ($setting.Name -like '*Password') { ConvertTo-SecureString $setting.Value -AsPlainText -Force } else { $setting.Value }
    }

    & (Join-Path $PSScriptRoot "..\integration\${Suite}Tests.ps1") @arguments
    $code = $LASTEXITCODE
}
catch { Write-Host "Suite stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage)" -ForegroundColor Red }
finally {
    Stop-Transcript | Out-Null
    Set-Content -Path (Join-Path $RunFolder "$Suite.exit") -Value $code
}
