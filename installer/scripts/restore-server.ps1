#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupFile,
    [string]$InstallDir = "C:\Program Files\SafiePOS"
)

$ErrorActionPreference = "Stop"

$DataDir    = Join-Path $env:ProgramData "SupermercadoERP"
$ServerJson = Join-Path $DataDir "server.json"
$Psql       = Join-Path $InstallDir "pgsql\bin\psql.exe"

if (-not (Test-Path $BackupFile)) { throw "No se encontró el archivo de backup: $BackupFile" }
if (-not (Test-Path $ServerJson)) { throw "No se encontró $ServerJson" }
if (-not (Test-Path $Psql))       { throw "No se encontró $Psql" }

# 1. Verificar SHA-256 si existe archivo .sha256 adjunto
$shaFile = "$BackupFile.sha256"
if (Test-Path $shaFile) {
    $expected = ((Get-Content $shaFile -Raw).Trim() -split '\s+')[0]
    $actual   = (Get-FileHash -Path $BackupFile -Algorithm SHA256).Hash
    if ($expected -ine $actual) {
        throw "INTEGRIDAD COMPROMETIDA: el SHA-256 de $BackupFile no coincide con $shaFile."
    }
    Write-Host "==> Integridad SHA-256 verificada."
}

# 2. Respaldo preventivo antes de restaurar
$backupScript = Join-Path $InstallDir "scripts\backup-server.ps1"
if (Test-Path $backupScript) {
    Write-Host "==> Generando respaldo preventivo previo a la restauración..."
    & $backupScript -InstallDir $InstallDir
}

$cfg = Get-Content $ServerJson -Raw | ConvertFrom-Json
$connStr = $cfg.ConnectionStrings.DefaultConnection
$parts = @{}
foreach ($kv in ($connStr -split ';')) {
    if ($kv -match '^\s*([^=]+)=(.*)$') { $parts[$matches[1].Trim().ToLowerInvariant()] = $matches[2].Trim() }
}

$pgHost = if ($parts.ContainsKey("host")) { $parts["host"] } else { "127.0.0.1" }
$pgPort = if ($parts.ContainsKey("port")) { $parts["port"] } else { "5433" }
$pgUser = if ($parts.ContainsKey("username")) { $parts["username"] } else { "postgres" }
$pgDb   = if ($parts.ContainsKey("database")) { $parts["database"] } else { "supermercado_erp" }
$pgPass = if ($parts.ContainsKey("password")) { $parts["password"] } else { "" }

# 3. Detener la API para evitar escrituras durante la restauración
$apiSvc = Get-Service -Name "SafiePOS-Api" -ErrorAction SilentlyContinue
if ($apiSvc -and $apiSvc.Status -eq "Running") {
    Write-Host "==> Deteniendo SafiePOS-Api..."
    Stop-Service -Name "SafiePOS-Api" -Force
}

$env:PGPASSWORD = $pgPass
try {
    Write-Host "==> Cerrando conexiones activas y limpiando esquema public..."
    & $Psql -h $pgHost -p $pgPort -U $pgUser -d $pgDb -v ON_ERROR_STOP=1 -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid(); DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;"
    if ($LASTEXITCODE -ne 0) { throw "No se pudo preparar la base para restauración." }

    Write-Host "==> Restaurando $BackupFile..."
    & $Psql -h $pgHost -p $pgPort -U $pgUser -d $pgDb -v ON_ERROR_STOP=1 -f $BackupFile
    if ($LASTEXITCODE -ne 0) { throw "psql falló durante la restauración ($LASTEXITCODE)." }
} finally {
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    if ($apiSvc) {
        Write-Host "==> Reiniciando SafiePOS-Api (aplicará migraciones pendientes automáticamente)..."
        Start-Service -Name "SafiePOS-Api"
    }
}

Write-Host "==> Restauración completada correctamente."
