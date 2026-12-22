# Retire le service IlotFans. À lancer en administrateur. Les ventilateurs reviennent au BIOS.
#Requires -RunAsAdministrator
if (Get-Service IlotFans -ErrorAction SilentlyContinue) {
    Stop-Service IlotFans -Force
    sc.exe delete IlotFans | Out-Null
}
Remove-Item (Join-Path $env:ProgramFiles 'Ilot\IlotFans') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'IlotFans retiré.' -ForegroundColor Green
Start-Sleep -Seconds 3
