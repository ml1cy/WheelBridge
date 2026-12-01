<#
 Builds a single-file WheelBridge.exe into dist\ (Windows, x64).
 Default is self-contained (no .NET install needed, ~70 MB). Use -FrameworkDependent for a small exe that
 needs the .NET 8 ASP.NET Core runtime installed.
#>
param([switch]$FrameworkDependent)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }

dotnet publish "$root\src\WheelBridge.Host" -c Release -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o "$root\dist"
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

Write-Host "`nBuilt: $root\dist\WheelBridge.exe"
