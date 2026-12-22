# Removes the IlotFans service. Run as administrator. Fans go back to the BIOS.
#Requires -RunAsAdministrator
if (Get-Service IlotFans -ErrorAction SilentlyContinue) {
    Stop-Service IlotFans -Force
    sc.exe delete IlotFans | Out-Null
}
Remove-Item (Join-Path $env:ProgramFiles 'Ilot\IlotFans') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'IlotFans removed.' -ForegroundColor Green
Start-Sleep -Seconds 3
