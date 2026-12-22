# Installs (or updates) the IlotFans service. Run as administrator.
#   -UserSid : the Windows account allowed to talk to the service (default: the account running this script).
param([string]$UserSid)
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'publish'
$dst = Join-Path $env:ProgramFiles 'Ilot\IlotFans'   # only administrators can modify this folder
if (-not (Test-Path (Join-Path $src 'IlotFans.exe'))) {
    throw "Service not built: $src\IlotFans.exe not found. Run: dotnet publish IlotFans -c Release -o IlotFans\publish"
}
if (-not $UserSid) { $UserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
$null = New-Object Security.Principal.SecurityIdentifier($UserSid)   # validates the format

if (Get-Service IlotFans -ErrorAction SilentlyContinue) {
    Stop-Service IlotFans -Force
    sc.exe delete IlotFans | Out-Null
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Force $dst | Out-Null
Copy-Item (Join-Path $src '*') $dst -Recurse -Force
Set-Content -Path (Join-Path $dst 'user.txt') -Value $UserSid -Encoding ascii
Remove-Item (Join-Path $dst 'utilisateur.txt') -ErrorAction SilentlyContinue

New-Service -Name IlotFans -BinaryPathName "`"$dst\IlotFans.exe`"" -DisplayName 'Ilot - fans' `
    -Description 'Reads and sets fan speeds for Ilot. Hands control back to the BIOS when Ilot goes quiet.' `
    -StartupType Automatic | Out-Null
sc.exe failure IlotFans reset= 86400 actions= restart/5000/restart/5000// | Out-Null
Start-Service IlotFans
Write-Host "IlotFans installed and running ($dst)." -ForegroundColor Green
Start-Sleep -Seconds 3
