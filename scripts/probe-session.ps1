<#
 Guided Milestone 0 hardware session (see PLAN.md and CLAUDE.md).

 Walks you through each measurement one physical action at a time, runs `WheelBridge.exe --probe` for each,
 and writes a folder with the raw probe files and report.md, ready to paste into CLAUDE.md "Hardware facts".
 Takes about 5 minutes. Nothing is installed and no virtual device is created.

 Each probe runs as LocalSystem (through a temporary scheduled task, removed afterwards), because on Windows 11
 25H2 the 458 Spider is only listed to LocalSystem processes; as the normal or even elevated user, RacingWheel is
 empty (see CLAUDE.md, 2026-12-02). That needs admin, so the script asks for elevation (one UAC prompt) and
 reopens itself in an admin window.

   .\scripts\probe-session.ps1                          uses dist\WheelBridge.exe, probes as LocalSystem
   .\scripts\probe-session.ps1 -Exe C:\path\WheelBridge.exe
   .\scripts\probe-session.ps1 -AsUser                  probe as the current user instead (old behaviour)
   .\scripts\probe-session.ps1 -Simulate -NoPrompt      self-test with a fake wheel, no questions asked (implies -AsUser)

 Works in Windows PowerShell 5.1 and PowerShell 7.
#>
param(
    [string]$Exe = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\WheelBridge.exe'),
    [string]$OutDir,
    [switch]$Simulate,
    [switch]$NoPrompt,
    [switch]$AsUser
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Exe)) { throw "Not found: $Exe. Build it with scripts\build.ps1 or pass -Exe." }
$Exe = (Resolve-Path $Exe).Path
if (-not $OutDir) { $OutDir = Join-Path (Get-Location) ("probe-session-" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$AsSystem = -not ($AsUser -or $Simulate)

if ($AsSystem) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        # Reopen elevated. Pass the resolved paths: an admin window starts in System32, not here.
        $relaunch = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-File', "`"$PSCommandPath`"",
                      '-Exe', "`"$Exe`"", '-OutDir', "`"$OutDir`"")
        if ($NoPrompt) { $relaunch += '-NoPrompt' }
        $shell = (Get-Process -Id $PID).Path
        Write-Host 'Reading the wheel needs admin rights. Approve the prompt; the session continues in a new window.' -ForegroundColor Cyan
        Start-Process -FilePath $shell -Verb RunAs -ArgumentList $relaunch | Out-Null
        exit 0
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

# ---------- helpers ----------

function Say([string]$text) { Write-Host ""; Write-Host $text -ForegroundColor Cyan }

function Ask([string]$question, [string]$default = '') {
    if ($NoPrompt) { return $default }
    return Read-Host $question
}

function Pause-For([string]$instruction) {
    Say $instruction
    if (-not $NoPrompt) { [void](Read-Host 'Press Enter when ready') }
}

# Starts the probe as its own windowless process (like the real bridge runs) and returns a handle for Wait-Probe /
# Stop-Probe. With $AsSystem it runs as LocalSystem through a temporary scheduled task.
$TaskPrefix = 'WheelBridgeProbe-'
function Start-Probe([string]$name, [double]$seconds, [int]$hz = 500) {
    $file = Join-Path $OutDir "$name.jsonl"
    if (Test-Path $file) { Remove-Item $file -Force }
    $probeArgs = @('--probe', '--hz', "$hz", '--seconds', "$seconds", '--out', "`"$file`"")
    if ($Simulate) { $probeArgs += '--simulate' }
    $exePath = $Exe; $exeArgs = $probeArgs
    if ($Exe.EndsWith('.dll')) { $exePath = 'dotnet'; $exeArgs = @("`"$Exe`"") + $probeArgs }

    if ($AsSystem) {
        $task = $TaskPrefix + $name
        $action = New-ScheduledTaskAction -Execute $exePath -Argument ($exeArgs -join ' ')
        $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 1)
        Register-ScheduledTask -TaskName $task -Action $action -Principal $principal -Settings $settings -Force | Out-Null
        Start-ScheduledTask -TaskName $task
        return @{ Task = $task; File = $file; Seconds = $seconds }
    }
    if ($Exe.EndsWith('.dll')) {
        $p = Start-Process -FilePath $exePath -ArgumentList $exeArgs -PassThru -NoNewWindow
    } else {
        $p = Start-Process -FilePath $exePath -ArgumentList $exeArgs -PassThru
    }
    return @{ Process = $p; File = $file; Seconds = $seconds }
}

function Remove-ProbeTask([string]$task) {
    try { Stop-ScheduledTask -TaskName $task -ErrorAction Stop } catch { }
    try { Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction Stop } catch { }
}

function Wait-Probe($probe) {
    if ($probe.Task) {
        # A task reports Running until the probe exits; give it its duration plus start-up slack.
        $deadline = (Get-Date).AddSeconds($probe.Seconds + 20)
        Start-Sleep -Milliseconds 500
        while (@('Running', 'Queued') -contains [string](Get-ScheduledTask -TaskName $probe.Task).State -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 250
        }
        Remove-ProbeTask $probe.Task
    } else {
        $probe.Process.WaitForExit()
    }
    return Read-Probe $probe.File
}

function Stop-Probe($probe) {
    if ($probe.Task) { Remove-ProbeTask $probe.Task }
    elseif (-not $probe.Process.HasExited) { Stop-Process -Id $probe.Process.Id -Force }
}

function Read-ProbeText([string]$file) {
    if (-not (Test-Path $file)) { return '' }
    try {
        # Open with ReadWrite sharing: the probe may still be writing this file.
        $fs = New-Object System.IO.FileStream($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    } catch { return '' }   # just created by the SYSTEM task; try again on the next poll
    try { return (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
}

# Only the press lines, parsed. Cheap enough to poll: the file also holds hundreds of reading lines.
function Read-PressLines([string]$file) {
    foreach ($l in ((Read-ProbeText $file) -split "`r?`n")) {
        if ($l -like '*"type":"press"*') { try { $l | ConvertFrom-Json } catch { } }
    }
}

function Read-Probe([string]$file) {
    $lines = @()
    $text = Read-ProbeText $file
    foreach ($l in ($text -split "`r?`n")) {
        if (-not $l) { continue }
        try { $lines += ($l | ConvertFrom-Json) } catch { }   # a half-written last line is fine to skip
    }
    return $lines
}

# Runs a probe for $seconds while the owner holds a position, and returns its lines.
function Invoke-Step([string]$name, [string]$instruction, [double]$seconds = 4) {
    Pause-For $instruction
    Write-Host "  Measuring for $seconds s... keep holding." -ForegroundColor Yellow
    $lines = Wait-Probe (Start-Probe $name $seconds)
    Write-Host "  Done. You can let go."
    return $lines
}

# Waits until a started probe has written its first device/rate line (a SYSTEM task takes a moment to start).
function Wait-ProbeStarted($probe) {
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        if ((Read-ProbeText $probe.File) -match '"type":"(device|rate)"') { return }
        Start-Sleep -Milliseconds 100
    }
}

# For holding a position. The wheel only reports when something changes, so a probe started while the owner already
# holds still gets nothing but an empty reading (ts 0). So: start measuring first, then say GO, so the movement
# into position is captured. Redoes the step once if no live reading arrived.
function Invoke-MoveStep([string]$name, [string]$instruction, [double]$seconds = 5) {
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        Say $instruction
        if (-not $NoPrompt) { [void](Read-Host 'Get ready, but do NOT move yet. Press Enter') }
        $probe = Start-Probe $name ($seconds + 2)
        Wait-ProbeStarted $probe
        Write-Host '  GO: do it now, and hold it until this says you can let go.' -ForegroundColor Yellow
        try { [console]::Beep(660, 150) } catch { }
        $lines = Wait-Probe $probe
        Write-Host '  Done. You can let go.'
        $stats = LiveStats $lines
        if ($stats) { return $stats }
        Write-Host '  The wheel sent nothing during that step. Let''s do it once more; start moving only after GO.' -ForegroundColor Yellow
    }
    return $null
}

# Min/max per axis over readings that carry real wheel data. A reading with ts 0 is "no report yet", not a real
# zero, so it is skipped (the probe's own summary includes it).
function LiveStats($lines) {
    $live = @($lines | Where-Object { $_.type -eq 'reading' -and [double]$_.ts -ne 0 })
    if ($live.Count -eq 0) { return $null }
    $o = [ordered]@{}
    foreach ($axis in 'steering', 'throttle', 'brake', 'clutch') {
        $m = $live | Measure-Object $axis -Minimum -Maximum
        $o[$axis] = [pscustomobject]@{ min = $m.Minimum; max = $m.Maximum }
    }
    return [pscustomobject]$o
}
function Fmt($v) { if ($null -eq $v) { return 'n/a' }; return ([double]$v).ToString('0.####', [Globalization.CultureInfo]::InvariantCulture) }
function Spread($range) { if ($null -eq $range) { return $null }; return [double]$range.max - [double]$range.min }

$report = New-Object System.Collections.Generic.List[string]
function Add-Row([string]$fact, [string]$value, [string]$how) { $report.Add("| $fact | $value | $how |") }

# ---------- the session ----------

function Remove-LeftoverTasks {
    if ($AsSystem) { Get-ScheduledTask -TaskName "$TaskPrefix*" -ErrorAction SilentlyContinue | ForEach-Object { Remove-ProbeTask $_.TaskName } }
}
Remove-LeftoverTasks   # from a session that was stopped with Ctrl+C

Say "WheelBridge hardware session. Results go to: $OutDir"
if ($AsSystem) { Write-Host 'Probes run as LocalSystem (temporary scheduled tasks named WheelBridgeProbe-*, removed when done).' }
Write-Host "Plug the wheel and pedals in now. Close any other wheel tools. Follow each instruction exactly."

# 1. Identity and resting values.
$rest = Invoke-Step 'rest' 'Step 1/7: Centre the wheel, then take your hands and feet OFF the wheel and pedals.' 5
$dev = @($rest | Where-Object { $_.type -eq 'device' -and $_.connected }) | Select-Object -First 1
$sRest = LiveStats $rest
if (-not $dev) {
    if ($AsSystem) {
        Say 'No wheel was detected. Check the USB cable (the Xbox button on the wheel should be lit), replug it, then run this again.'
    } else {
        Say 'No wheel was detected. Some wheels are only visible to LocalSystem: run this again without -AsUser.'
    }
    Remove-LeftoverTasks
    exit 1
}
Write-Host ("  Found: {0} ({1})" -f $dev.name, $dev.vidPid) -ForegroundColor Green

# 2-3. Steering extremes.
$left = Invoke-MoveStep 'steer-left' 'Step 2/7: Start with the wheel centred. At GO, turn it FULLY LEFT, as far as it goes, and hold it there.'
$right = Invoke-MoveStep 'steer-right' 'Step 3/7: Start with the wheel centred. At GO, turn it FULLY RIGHT, as far as it goes, and hold it there.'

# 4-5. Pedals floored.
$thr = Invoke-MoveStep 'throttle' 'Step 4/7: Feet off the pedals. At GO, press the THROTTLE (right pedal) all the way down and hold it.'
$brk = Invoke-MoveStep 'brake' 'Step 5/7: Feet off the pedals. At GO, press the BRAKE pedal all the way down and hold it.'

# 6. Buttons, one at a time, with the label printed on each.
Say 'Step 6/7: Buttons, one at a time. Press ONE button on the wheel and let go. The script shows what it saw and asks what is printed on that button.'
Write-Host 'Do every button: both gear paddles, all four D-pad directions, and the rest. When all are done, press Enter here.'
$btnProbe = Start-Probe 'buttons' 900
Wait-ProbeStarted $btnProbe
$seen = 0
$buttonRows = New-Object System.Collections.Generic.List[string]
$i = 0
while ($true) {
    $i++
    if ($NoPrompt) {
        if ($i -gt 1) { break }
        Start-Sleep -Seconds 3
    } else {
        Write-Host ''
        Write-Host "  Button ${i}: press a button on the wheel now (or press Enter here if you have done them all)." -ForegroundColor Cyan
        $finished = $false
        while ($true) {
            if ([Console]::KeyAvailable -and [Console]::ReadKey($true).Key -eq 'Enter') { $finished = $true; break }
            if (@(Read-PressLines $btnProbe.File).Count -gt $seen) { Start-Sleep -Milliseconds 400; break }   # let a release/second bit land
            Start-Sleep -Milliseconds 100
        }
        if ($finished) { break }
    }
    $presses = @(Read-PressLines $btnProbe.File)
    $new = @($presses | Select-Object -Skip $seen)
    $seen = $presses.Count
    if ($new.Count -eq 0) { $i--; continue }
    $desc = ($new | ForEach-Object { "bit $($_.bit) = $($_.name)" }) -join ', '
    if ($new.Count -gt 1) { $desc += ' (more than one bit: were several buttons pressed?)' }
    Write-Host "  Saw: $desc" -ForegroundColor Green
    if ($NoPrompt) { $label = 'self-test' }
    else {
        $label = Read-Host '  What is printed on that button? (e.g. A, Menu, left paddle, D-pad up)'
        $seen = @(Read-PressLines $btnProbe.File).Count   # ignore anything pressed while typing
    }
    if (-not $label) { $label = '(no label)' }
    $buttonRows.Add("| $label | $desc |")
}
Stop-Probe $btnProbe

$degrees = Ask 'How many degrees does the wheel turn lock to lock? (from the manual or box; empty if unsure)' ''

# 7. Background input: the big unknown.
Pause-For ('Step 7/7: Background input. After you press Enter you have 8 seconds to click into ANOTHER window ' +
    '(a game is best; any app works). Then keep turning the wheel slowly left and right until this window says stop (about 30 s).')
$bg = Wait-Probe (Start-Probe 'background' 40)
try { [console]::Beep(880, 300) } catch { }   # Windows only
Say 'Stop. You can come back to this window.'
$bgReadings = @($bg | Where-Object { $_.type -eq 'reading' -and $_.t -ge 10000 })
$bgRates = @($bg | Where-Object { $_.type -eq 'rate' -and $_.t -ge 10000 })
$bgFrozen = @($bgRates | Where-Object { $_.deviceUpdates -eq 0 }).Count
$bgVerdict = if ($bgReadings.Count -ge 20 -and $bgFrozen -le 2) { 'YES: input kept arriving with another window focused' }
             elseif ($bgReadings.Count -eq 0) { 'NO: no readings at all while another window was focused' }
             else { "UNCLEAR: $($bgReadings.Count) readings, $bgFrozen of $($bgRates.Count) seconds without fresh reports" }

# Timing: hands off.
Say 'Last part: timing. Leave the wheel alone for 20 seconds.'
$timing = @{}
foreach ($hz in 250, 1000) {
    $lines = Wait-Probe (Start-Probe "timing-$hz" 10 $hz)
    $rates = @($lines | Where-Object { $_.type -eq 'rate' } | Select-Object -Skip 1)   # first second includes start-up
    if ($rates.Count -gt 0) {
        $timing[$hz] = '{0} Hz, p99 {1} ms, max {2} ms, {3} wheel reports/s' -f `
            (Fmt (($rates | Measure-Object loopHz -Average).Average)),
            (Fmt (($rates | Measure-Object intervalP99Ms -Maximum).Maximum)),
            (Fmt (($rates | Measure-Object intervalMaxMs -Maximum).Maximum)),
            (Fmt (($rates | Measure-Object deviceUpdates -Average).Average))
    } else { $timing[$hz] = 'no data' }
}

# ---------- report ----------

$report.Add("## Hardware facts (probe session $(Get-Date -Format 'yyyy-MM-dd HH:mm'))")
$report.Add('')
$report.Add('| Fact | Value | How measured |')
$report.Add('|---|---|---|')
Add-Row 'Windows display name' $dev.name '`device.name`'
Add-Row 'VID:PID' $dev.vidPid '`device.vidPid`'
Add-Row 'HasClutch / HasHandbrake / WheelMotor' "$($dev.hasClutch) / $($dev.hasHandbrake) / $($dev.hasForceFeedback)" '`device` line'
Add-Row 'Steering full left / centre / full right' ("{0} / {1}..{2} / {3}" -f (Fmt $left.steering.min), (Fmt $sRest.steering.min), (Fmt $sRest.steering.max), (Fmt $right.steering.max)) 'live readings (ts != 0)'
Add-Row 'Throttle released (min..max) / floored' ("{0}..{1} / {2}" -f (Fmt $sRest.throttle.min), (Fmt $sRest.throttle.max), (Fmt $thr.throttle.max)) 'live readings (ts != 0)'
Add-Row 'Brake released (min..max) / floored' ("{0}..{1} / {2}" -f (Fmt $sRest.brake.min), (Fmt $sRest.brake.max), (Fmt $brk.brake.max)) 'live readings (ts != 0)'
Add-Row 'Resting noise (max-min) steer / throttle / brake' ("{0} / {1} / {2}" -f (Fmt (Spread $sRest.steering)), (Fmt (Spread $sRest.throttle)), (Fmt (Spread $sRest.brake))) '5 s hands off'
Add-Row 'Physical rotation, lock to lock' $(if ($degrees) { "$degrees deg (owner)" } else { 'not given' }) 'owner / manual'
Add-Row 'Loop at 250 Hz' $timing[250] 'windowless probe, 10 s'
Add-Row 'Loop at 1000 Hz' $timing[1000] 'windowless probe, 10 s'
Add-Row 'Input keeps arriving with another window focused' $bgVerdict 'windowless probe, 30 s while unfocused'
$report.Add('')
$report.Add('Button map (label on the wheel -> bit -> `PhysButtons.Names`):')
$report.Add('')
$report.Add('| Label | Bit(s) |')
$report.Add('|---|---|')
foreach ($r in $buttonRows) { $report.Add($r) }
if ($buttonRows.Count -eq 0) { $report.Add('| (none recorded) | |') }

Remove-LeftoverTasks
$reportPath = Join-Path $OutDir 'report.md'
[System.IO.File]::WriteAllLines($reportPath, $report)
Say "Report written to $reportPath"
Write-Host ''
$report | ForEach-Object { Write-Host $_ }
Write-Host ''
Write-Host "Send the whole folder (or paste report.md) back: $OutDir"
