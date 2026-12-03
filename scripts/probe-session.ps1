<#
 Guided Milestone 0 hardware session (see PLAN.md and CLAUDE.md).

 Walks you through each measurement one physical action at a time, runs `WheelBridge.exe --probe` for each,
 and writes a folder with the raw probe files and report.md, ready to paste into CLAUDE.md "Hardware facts".
 Takes about 5 minutes. Nothing is installed and no virtual device is created.

   .\scripts\probe-session.ps1                          uses dist\WheelBridge.exe
   .\scripts\probe-session.ps1 -Exe C:\path\WheelBridge.exe
   .\scripts\probe-session.ps1 -Simulate -NoPrompt      self-test with a fake wheel, no questions asked

 Works in Windows PowerShell 5.1 and PowerShell 7.
#>
param(
    [string]$Exe = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\WheelBridge.exe'),
    [string]$OutDir,
    [switch]$Simulate,
    [switch]$NoPrompt
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Exe)) { throw "Not found: $Exe. Build it with scripts\build.ps1 or pass -Exe." }
$Exe = (Resolve-Path $Exe).Path
if (-not $OutDir) { $OutDir = Join-Path (Get-Location) ("probe-session-" + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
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

# Starts the probe as its own windowless process (like the real bridge runs) and returns the process.
function Start-Probe([string]$name, [double]$seconds, [int]$hz = 500) {
    $file = Join-Path $OutDir "$name.jsonl"
    $probeArgs = @('--probe', '--hz', "$hz", '--seconds', "$seconds", '--out', "`"$file`"")
    if ($Simulate) { $probeArgs += '--simulate' }
    if ($Exe.EndsWith('.dll')) {
        $p = Start-Process -FilePath 'dotnet' -ArgumentList (@("`"$Exe`"") + $probeArgs) -PassThru -NoNewWindow
    } else {
        $p = Start-Process -FilePath $Exe -ArgumentList $probeArgs -PassThru
    }
    return @{ Process = $p; File = $file }
}

function Wait-Probe($probe) {
    $probe.Process.WaitForExit()
    return Read-Probe $probe.File
}

function Read-Probe([string]$file) {
    if (-not (Test-Path $file)) { return @() }
    $lines = @()
    # Open with ReadWrite sharing: the probe may still be writing this file.
    $fs = New-Object System.IO.FileStream($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try { $text = (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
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

function Summary($lines) { return @($lines | Where-Object { $_.type -eq 'summary' }) | Select-Object -Last 1 }
function Fmt($v) { if ($null -eq $v) { return 'n/a' }; return ([double]$v).ToString('0.####', [Globalization.CultureInfo]::InvariantCulture) }
function Spread($range) { if ($null -eq $range) { return $null }; return [double]$range.max - [double]$range.min }

$report = New-Object System.Collections.Generic.List[string]
function Add-Row([string]$fact, [string]$value, [string]$how) { $report.Add("| $fact | $value | $how |") }

# ---------- the session ----------

Say "WheelBridge hardware session. Results go to: $OutDir"
Write-Host "Plug the wheel and pedals in now. Close any other wheel tools. Follow each instruction exactly."

# 1. Identity and resting values.
$rest = Invoke-Step 'rest' 'Step 1/7: Centre the wheel, then take your hands and feet OFF the wheel and pedals.' 5
$dev = @($rest | Where-Object { $_.type -eq 'device' -and $_.connected }) | Select-Object -First 1
$sRest = Summary $rest
if (-not $dev) {
    Say 'No racing wheel was detected. Collecting diagnostics (about 5 seconds)...'
    $diag = Join-Path $OutDir 'diagnose.txt'
    $devFile = Join-Path $OutDir 'devices.jsonl'
    # 1. Everything Windows.Gaming.Input sees, as any controller type.
    if ($Exe.EndsWith('.dll')) { $p = Start-Process -FilePath 'dotnet' -ArgumentList @("`"$Exe`"", '--devices', '--out', "`"$devFile`"") -PassThru -NoNewWindow }
    else { $p = Start-Process -FilePath $Exe -ArgumentList @('--devices', '--out', "`"$devFile`"") -PassThru }
    $p.WaitForExit()
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('=== Windows.Gaming.Input (WheelBridge.exe --devices) ===')
    if (Test-Path $devFile) { foreach ($l in [System.IO.File]::ReadAllLines($devFile)) { $lines.Add($l) } } else { $lines.Add('(no output)') }
    # 2. What Plug and Play has: anything Thrustmaster (USB vendor 044F), Xbox or game-controller related.
    $lines.Add('')
    $lines.Add('=== Plug and Play devices (Thrustmaster / Xbox / game controllers) ===')
    try {
        $pnp = Get-PnpDevice -ErrorAction Stop | Where-Object {
            $_.InstanceId -match 'VID_044F' -or $_.Class -match 'Xbox|XnaComposite|HIDClass' -and $_.FriendlyName -match 'game|controller|wheel|Xbox|Thrustmaster' -or
            $_.FriendlyName -match 'Thrustmaster|Xbox|wheel|racing'
        }
        if (-not $pnp) { $lines.Add('(none found)') }
        foreach ($d in $pnp) { $lines.Add(('{0} | {1} | {2} | {3}' -f $d.Status, $d.Class, $d.FriendlyName, $d.InstanceId)) }
    } catch { $lines.Add('Get-PnpDevice failed: ' + $_.Exception.Message) }
    [System.IO.File]::WriteAllLines($diag, $lines)
    Write-Host ''
    $lines | ForEach-Object { Write-Host $_ }
    Say "No wheel found. Please send back this file: $diag"
    Write-Host 'Also worth checking: is the wheel plugged straight into the PC (not a hub), and is its mode switch/LED showing it is on?'
    exit 1
}
Write-Host ("  Found: {0} ({1})" -f $dev.name, $dev.vidPid) -ForegroundColor Green

# 2-3. Steering extremes.
$left = Summary (Invoke-Step 'steer-left' 'Step 2/7: Turn the wheel FULLY LEFT, as far as it goes, and hold it there.')
$right = Summary (Invoke-Step 'steer-right' 'Step 3/7: Turn the wheel FULLY RIGHT, as far as it goes, and hold it there.')

# 4-5. Pedals floored.
$thr = Summary (Invoke-Step 'throttle' 'Step 4/7: Press the THROTTLE (right pedal) all the way down and hold it.')
$brk = Summary (Invoke-Step 'brake' 'Step 5/7: Press the BRAKE pedal all the way down and hold it.')

# 6. Buttons, one at a time, with the label printed on each.
Say 'Step 6/7: Buttons. For each button: press it ONCE and release it, then type what is printed on it (e.g. A, RB, Menu, left paddle).'
Write-Host 'Include the gear paddles and every D-pad direction. Leave the label empty and press Enter when you are done.'
$btnProbe = Start-Probe 'buttons' 600
Start-Sleep -Milliseconds 1500
$seen = 0
$buttonRows = New-Object System.Collections.Generic.List[string]
$i = 0
while ($true) {
    $i++
    if ($NoPrompt) { if ($i -gt 1) { break }; Start-Sleep -Seconds 3; $label = 'self-test' }
    else { $label = Read-Host "  Button $i label (empty to finish)" }
    if (-not $label) { break }
    Start-Sleep -Milliseconds 300
    $presses = @(Read-Probe $btnProbe.File | Where-Object { $_.type -eq 'press' })
    $new = @($presses | Select-Object -Skip $seen)
    $seen = $presses.Count
    if ($new.Count -eq 0) { Write-Host '  No press was seen. Try that button again.' -ForegroundColor Yellow; $i--; continue }
    $desc = ($new | ForEach-Object { "bit $($_.bit) = $($_.name)" }) -join ', '
    if ($new.Count -gt 1) { $desc += ' (more than one bit: were several buttons pressed?)' }
    Write-Host "  $label -> $desc"
    $buttonRows.Add("| $label | $desc |")
}
if (-not $btnProbe.Process.HasExited) { Stop-Process -Id $btnProbe.Process.Id -Force }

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
Add-Row 'Steering full left / centre / full right' ("{0} / {1}..{2} / {3}" -f (Fmt $left.steering.min), (Fmt $sRest.steering.min), (Fmt $sRest.steering.max), (Fmt $right.steering.max)) 'probe summaries'
Add-Row 'Throttle released (min..max) / floored' ("{0}..{1} / {2}" -f (Fmt $sRest.throttle.min), (Fmt $sRest.throttle.max), (Fmt $thr.throttle.max)) 'probe summaries'
Add-Row 'Brake released (min..max) / floored' ("{0}..{1} / {2}" -f (Fmt $sRest.brake.min), (Fmt $sRest.brake.max), (Fmt $brk.brake.max)) 'probe summaries'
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

$reportPath = Join-Path $OutDir 'report.md'
[System.IO.File]::WriteAllLines($reportPath, $report)
Say "Report written to $reportPath"
Write-Host ''
$report | ForEach-Object { Write-Host $_ }
Write-Host ''
Write-Host "Send the whole folder (or paste report.md) back: $OutDir"
