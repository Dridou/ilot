# Installe (ou met à jour) le service IlotFans. À lancer en administrateur.
#   -UserSid : le compte Windows autorisé à parler au service (par défaut : celui qui lance le script).
param([string]$UserSid)
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'publish'
$dst = Join-Path $env:ProgramFiles 'Ilot\IlotFans'   # dossier modifiable seulement par un administrateur
if (-not (Test-Path (Join-Path $src 'IlotFans.exe'))) { throw "Service pas compilé : $src\IlotFans.exe introuvable." }
if (-not $UserSid) { $UserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
$null = New-Object Security.Principal.SecurityIdentifier($UserSid)   # vérifie le format

if (Get-Service IlotFans -ErrorAction SilentlyContinue) {
    Stop-Service IlotFans -Force
    sc.exe delete IlotFans | Out-Null
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Force $dst | Out-Null
Copy-Item (Join-Path $src '*') $dst -Recurse -Force
Set-Content -Path (Join-Path $dst 'utilisateur.txt') -Value $UserSid -Encoding ascii

New-Service -Name IlotFans -BinaryPathName "`"$dst\IlotFans.exe`"" -DisplayName 'Ilot - ventilateurs' `
    -Description 'Lit et règle les ventilateurs pour Ilot. Rend la main au BIOS sans nouvelles d''Ilot.' `
    -StartupType Automatic | Out-Null
sc.exe failure IlotFans reset= 86400 actions= restart/5000/restart/5000// | Out-Null
Start-Service IlotFans
Write-Host "IlotFans installé et démarré ($dst)." -ForegroundColor Green
Start-Sleep -Seconds 3
