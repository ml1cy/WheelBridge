<#
 Starts WheelBridge when you sign in to Windows (per-user, no admin needed).
   .\scripts\autostart.ps1            enable
   .\scripts\autostart.ps1 -Remove    disable
#>
param(
    [switch]$Remove,
    [string]$Exe = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\WheelBridge.exe')
)

$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$name = 'WheelBridge'

if ($Remove) {
    Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue
    Write-Host 'WheelBridge will no longer start at sign-in.'
    return
}

if (-not (Test-Path $Exe)) { throw "Not found: $Exe. Run scripts\build.ps1 first." }
Set-ItemProperty -Path $key -Name $name -Value "`"$Exe`""
Write-Host "WheelBridge will start at sign-in: $Exe"
Write-Host 'Open the settings page any time with:  WheelBridge.exe --open'
