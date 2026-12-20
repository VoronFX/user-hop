# Records README's switching animation in the checkpoint New-DemoCheckpoint.ps1 built: a loop through four
# accounts, each switch a different way. Home double-clicks its "Switch to Work" desktop shortcut, Work
# picks "Switch to Kids" from the pinned UserHop's jump list, Kids picks "Switch to Cat" in UserHop's
# window, which signs Cat in, and Cat clicks its "Switch to Home" pin. Home then clicks the desktop, so the
# last frame matches the first. The accounts click for real while this PC grabs the VM's screen as fast
# as Hyper-V allows. Writes the raw frames with their times, and the pointer's moves and clicks with their
# times and positions, to $Out for Render-Demo.ps1. Takes about two minutes.
param(
    [Parameter(Mandatory)][string]$VmName,
    # Home's credential: the administrator's password, with the account's new name.
    [Parameter(Mandatory)][pscredential]$HomeAccount,
    [string]$Checkpoint = 'UserHop demo',
    [string]$Out = (Join-Path $PSScriptRoot '..\..\artifacts\demo'),
    [int[]]$Size = @(800, 600),
    # Where the pointer starts and ends, on Home's desktop.
    [int[]]$Rest = @(470, 330),
    # Spots UI Automation can't find (see Guest.ps1): Home's "Switch to Work" desktop icon, "Switch to Kids"
    # in Work's open jump list, and "Switch to Cat" in UserHop's window on Kids.
    [int[]]$WorkShortcut = @(59, 393),
    [int[]]$KidsJumpItem = @(340, 452),
    [int[]]$CatButton = @(325, 198),
    # Leaves the VM running if the take fails, to look at what went wrong.
    [switch]$KeepRunning)

$ErrorActionPreference = 'Stop'
# The capture job starts in another folder, so it gets a full path.
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
Remove-Item -Recurse -Force $Out -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$Out\frames" | Out-Null

# Runs pointer actions "target|kind|holdMs", separated by ";", as $User. A target is "x,y" or "pin:<name>".
# Kinds: none (just move), click, double, right (opens a jump list), open (a click that opens a window),
# deselect (a click on the desktop, drawn without a ripple). Returns each move and click as
# step|kind|UTC ticks|x|y.
function Invoke-Pointer([string]$User, [string]$Actions, [string]$Step) {
    Invoke-Command -Session $session -ArgumentList $User, $Actions, $Step {
        param($user, $actions, $step)
        Invoke-As $user @"
$InputApi
foreach (`$action in '$actions' -split ';') {
    `$target, `$kind, `$hold = `$action -split '\|'
    `$x, `$y = if (`$target -match '^(\d+),(\d+)$') { [int]`$Matches[1], [int]`$Matches[2] } else { Find-Pin `$target.Substring(4) }
    [Native.Input]::SetCursorPos(`$x, `$y) | Out-Null
    "$step|move|`$([DateTime]::UtcNow.Ticks)|`$x|`$y"
    if (`$kind -eq 'none') { continue }
    Start-Sleep -Milliseconds `$hold
    "$step|`$kind|`$([DateTime]::UtcNow.Ticks)|`$x|`$y"
    switch (`$kind) {
        'double' { Push 2 4; Start-Sleep -Milliseconds 60; Push 2 4 }
        'right' { Push 8 16; Start-Sleep -Milliseconds 600 }
        'open' { Push 2 4; Start-Sleep -Milliseconds 900 }
        default { Push 2 4 }
    }
}
"@
    }
}

# Guest minus host clock, in ticks, from the round trip with the least delay.
function Get-ClockOffset {
    $best = $null
    foreach ($i in 1..12) {
        $before = [DateTime]::UtcNow.Ticks
        $guest = Invoke-Command -Session $session { [DateTime]::UtcNow.Ticks }
        $after = [DateTime]::UtcNow.Ticks
        if (-not $best -or ($after - $before) -lt $best.Rtt) { $best = @{ Rtt = $after - $before; Offset = $guest - ($before + $after) / 2 } }
    }
    $best
}

Restore-VMSnapshot -VMName $VmName -Name $Checkpoint -Confirm:$false
if ((Get-VM $VmName).State -ne 'Running') { Start-VM $VmName }
$recorded = $false
try {
    $deadline = (Get-Date).AddMinutes(2)
    while ($true) {
        try { $session = New-PSSession -VMName $VmName -Credential $HomeAccount; break } catch { if ((Get-Date) -gt $deadline) { throw }; Start-Sleep 2 }
    }
    Copy-Item -ToSession $session -Path (Join-Path $PSScriptRoot 'Guest.ps1') -Destination C:\Demo\Guest.ps1 -Force
    Invoke-Command -Session $session { . ([scriptblock]::Create((Get-Content C:\Demo\Guest.ps1 -Raw))) }

    # A click on the desktop clears the selection the checkpoint kept, as the last step does.
    Invoke-Pointer Home ('600,200|deselect|0;{0},{1}|none|0' -f $Rest[0], $Rest[1]) 'prep' | Out-Null
    $offsetBefore = Get-ClockOffset

    # A take lasts well under a minute; starting just after a minute begins keeps the taskbar clock the same
    # in the first and last frames.
    while ((Get-Date).Second -ge 2) { Start-Sleep -Milliseconds 200 }
    $capture = Start-Job -ArgumentList $Out, $VmName, $Size {
        param($out, $vmName, $size)
        $ErrorActionPreference = 'Stop'
        $service = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemManagementService
        $vm = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$vmName'"
        $settings = Get-CimAssociatedInstance -InputObject $vm -ResultClassName Msvm_VirtualSystemSettingData | Where-Object VirtualSystemType -eq 'Microsoft:Hyper-V:System:Realized'
        $arguments = @{ TargetSystem = $settings; WidthPixels = [uint16]$size[0]; HeightPixels = [uint16]$size[1] }
        $times = New-Object Collections.Generic.List[string]
        $n = 0
        while (-not (Test-Path "$out\stop")) {
            $before = [DateTime]::UtcNow.Ticks
            $image = (Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments $arguments).ImageData
            $after = [DateTime]::UtcNow.Ticks
            [IO.File]::WriteAllBytes(('{0}\frames\{1:D4}.raw' -f $out, $n), [byte[]]$image)
            $times.Add(('{0}|{1}' -f $n, [long](($before + $after) / 2)))
            $n++
        }
        [IO.File]::WriteAllLines("$out\frames.txt", $times)
    }
    try {
        $deadline = (Get-Date).AddSeconds(30)
        while (-not (Test-Path "$Out\frames\0003.raw")) {
            if ($capture.State -ne 'Running' -or (Get-Date) -gt $deadline) {
                $capture | Receive-Job
                throw "The screen capture didn't start."
            }
            Start-Sleep -Milliseconds 100
        }
        Start-Sleep -Milliseconds 1500

        $events = @()
        $events += Invoke-Pointer Home ('{0},{1}|double|400' -f $WorkShortcut[0], $WorkShortcut[1]) 'work'
        Invoke-Command -Session $session { Wait-Console Work }
        Start-Sleep -Milliseconds 1800
        $events += Invoke-Pointer Work ('pin:UserHop|right|400;{0},{1}|click|400' -f $KidsJumpItem[0], $KidsJumpItem[1]) 'kids'
        Invoke-Command -Session $session { Wait-Console Kids }
        Start-Sleep -Milliseconds 1000
        $events += Invoke-Pointer Kids ('pin:UserHop|open|400;{0},{1}|click|400' -f $CatButton[0], $CatButton[1]) 'cat'
        # Cat is signed out: the click signs Cat in, through the lock and sign-in screens.
        Invoke-Command -Session $session { Wait-Desktop Cat -TimeoutSeconds 60 }
        Start-Sleep 5
        $events += Invoke-Pointer Cat 'pin:Switch to Home|click|400' 'home'
        Invoke-Command -Session $session { Wait-Console Home }
        Start-Sleep -Milliseconds 1000
        $events += Invoke-Pointer Home ('{0},{1}|deselect|300' -f $Rest[0], $Rest[1]) 'rest'
        Start-Sleep -Milliseconds 2000
    }
    finally {
        Set-Content "$Out\stop" 1
        $capture | Wait-Job | Receive-Job
        $capture | Remove-Job
    }
    $offsetAfter = Get-ClockOffset
    $recorded = $true
}
finally {
    if ($session) { Remove-PSSession $session }
    if ($recorded -or -not $KeepRunning) { Stop-VM $VmName -TurnOff -Force }
}

$events | Set-Content "$Out\events.txt"
@{ Before = $offsetBefore; After = $offsetAfter; Size = $Size; Rest = $Rest } | ConvertTo-Json | Set-Content "$Out\meta.json"
'{0} frames; clocks {1:N0} ms apart before, {2:N0} ms after' -f (Get-ChildItem "$Out\frames").Count, ($offsetBefore.Offset / 1e4), ($offsetAfter.Offset / 1e4)
