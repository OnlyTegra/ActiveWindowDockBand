[CmdletBinding()]
param(
    [ValidateSet("Auto", "x64", "ARM64")]
    [string]$Platform = "Auto",

    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",

    [switch]$SkipRestart
)

$ErrorActionPreference = "Stop"

# Resolve target architecture automatically when set to Auto
if ($Platform -eq "Auto") {
    $osArch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    $Platform = if ($osArch -eq [System.Runtime.InteropServices.Architecture]::Arm64) { "ARM64" } else { "x64" }
}

# Locate dotnet executable
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $dotnet = $dotnetCmd.Source
} elseif (Test-Path "C:\Program Files\dotnet\dotnet.exe") {
    $dotnet = "C:\Program Files\dotnet\dotnet.exe"
} else {
    throw "Could not find dotnet SDK. Install .NET 10 SDK from https://dotnet.microsoft.com/download."
}

# Check Developer Mode (required for Add-AppxPackage -Register)
$appModel = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -ErrorAction SilentlyContinue
if ($appModel.AllowDevelopmentWithoutDevLicense -ne 1) {
    Write-Warning "Windows Developer Mode is NOT enabled (AllowDevelopmentWithoutDevLicense != 1)."
    Write-Warning "Enable it in Settings -> System -> For developers, then re-run this script."
    exit 1
}

$repoRoot = $PSScriptRoot
$solution = Join-Path $repoRoot "ActiveWindowDockBand.sln"

Write-Host "Installing ActiveWindowDockBand ($Configuration | $Platform)..." -ForegroundColor Cyan

# Stop running processes to prevent DLL file locks
Stop-Process -Name "ActiveWindowDockBand" -Force -ErrorAction SilentlyContinue
if (-not $SkipRestart) {
    Stop-Process -Name "Microsoft.CmdPal.UI" -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 600

# Restore & Build
& $dotnet restore $solution -p:Configuration=$Configuration -p:Platform=$Platform
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed with exit code $LASTEXITCODE."
}

& $dotnet build $solution -c $Configuration -p:Platform=$Platform --no-restore
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

# Locate generated AppxManifest.xml
$manifest = Get-ChildItem -Path (Join-Path $repoRoot "ActiveWindowDockBand\bin") -Recurse -Filter "AppxManifest.xml" |
    Where-Object { $_.FullName -match "\\$Platform\\$Configuration\\" } |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $manifest) {
    throw "Could not locate AppxManifest.xml for $Configuration|$Platform."
}

# Remove previous registration if present
foreach ($pkg in @(Get-AppxPackage *ActiveWindowDockBand*)) {
    Write-Host "Removing previous package: $($pkg.PackageFullName)"
    Remove-AppxPackage -Package $pkg.PackageFullName
}

Write-Host "Registering manifest: $manifest"
Add-AppxPackage -Register $manifest

$installed = Get-AppxPackage *ActiveWindowDockBand*
if (-not $installed -or $installed.Status -ne "Ok") {
    throw "Package registration failed or status is not Ok."
}

Write-Host "Registered: $($installed.PackageFullName) (Status: $($installed.Status))" -ForegroundColor Green

# Restart Command Palette so it discovers the extension immediately
if (-not $SkipRestart) {
    $cmdPalPkg = Get-AppxPackage *CommandPalette* | Select-Object -First 1
    if ($cmdPalPkg) {
        $appId = (Get-AppxPackageManifest $cmdPalPkg).Package.Applications.Application.Id
        if ($appId -is [array]) { $appId = $appId[0] }
        $aumid = "shell:AppsFolder\$($cmdPalPkg.PackageFamilyName)!$appId"
        Write-Host "Restarting Command Palette ($aumid)..."
        Start-Process "explorer.exe" $aumid
    } else {
        Write-Warning "PowerToys Command Palette package not found. Please start it manually."
    }
}

Write-Host "Done! Open Command Palette -> Settings -> Dock and add the 'Active Window' band." -ForegroundColor Green
