#Requires -RunAsAdministrator
$ErrorActionPreference = "SilentlyContinue"

$ApiServiceName = "SafiePOS-Api"
$PgServiceName  = "SafiePOS-PostgreSQL"
$FwRuleName     = "SafiePOS API HTTPS (LAN)"

foreach ($svcName in @($ApiServiceName, $PgServiceName)) {
    if (Get-Service -Name $svcName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $svcName -Force
        Start-Sleep -Seconds 2
        & sc.exe delete $svcName | Out-Null
    }
}

Remove-NetFirewallRule -DisplayName $FwRuleName -ErrorAction SilentlyContinue
Write-Host "Servicios SafiePOS detenidos y eliminados. Los datos en %ProgramData%\SupermercadoERP (pgdata y backups) se conservaron por seguridad."
