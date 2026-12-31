#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory = $true)]
    [string]$InstallDir,

    [int]$HttpsPort = 5443,
    [int]$PgPort = 5433,
    [switch]$LoadDemoData,
    [switch]$ConfigureLocalTerminal,
    [int]$LocalSucursalId = 1,
    [int]$LocalNumeroCaja = 1,
    [string]$LocalTerminalNombre = "Caja 1 (Servidor)",
    [ValidateSet("ELEGIBLE", "SALDO_A_FAVOR", "DEVOLVER_EFECTIVO", "SOLO_DEVOLUCIONES")]
    [string]$PoliticaAnulacionFiadoPagado = "ELEGIBLE"
)

$ErrorActionPreference = "Stop"

$DataDir   = Join-Path $env:ProgramData "SupermercadoERP"
$PgBin     = Join-Path $InstallDir "pgsql\bin"
$ApiExe    = Join-Path $InstallDir "api\SupermercadoERP.Api.exe"
$SchemaSql = Join-Path $InstallDir "schema.sql"
$SeedSql   = Join-Path $InstallDir "seed_demo.sql"

$PgDataDir   = Join-Path $DataDir "pgdata"
$CertsDir    = Join-Path $DataDir "certs"
$BackupsDir  = Join-Path $DataDir "backups"
$LogsDir     = Join-Path $DataDir "logs"
$PgKeyFile   = Join-Path $DataDir "pg.key"
$ServerJson  = Join-Path $DataDir "server.json"
$CertPfxPath = Join-Path $CertsDir "server.pfx"
$CertCerPath = Join-Path $CertsDir "server.cer"
$ThumbPath   = Join-Path $CertsDir "thumbprint.txt"
$ResumenPath = Join-Path $DataDir "datos-conexion-cajas.txt"

$PgServiceName  = "SafiePOS-PostgreSQL"
$ApiServiceName = "SafiePOS-Api"
$FwRuleName     = "SafiePOS API HTTPS (LAN)"

function New-RandomSecret([int]$Bytes = 36) {
    $buf = New-Object byte[] $Bytes
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $rng.GetBytes($buf)
    } finally {
        $rng.Dispose()
    }
    return [Convert]::ToBase64String($buf).Replace("+", "-").Replace("/", "_").TrimEnd("=")
}

function Write-Utf8NoBom([string]$Path, [string]$Content) {
    $enc = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Content, $enc)
}

function Restrict-FileAcl([string]$Path) {
    if (-not (Test-Path $Path)) { return }
    $acl = Get-Acl $Path
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($rule in @($acl.Access)) { $acl.RemoveAccessRule($rule) | Out-Null }
    $sysRule   = New-Object System.Security.AccessControl.FileSystemAccessRule("NT AUTHORITY\SYSTEM", "FullControl", "Allow")
    $adminRule = New-Object System.Security.AccessControl.FileSystemAccessRule("BUILTIN\Administrators", "FullControl", "Allow")
    $acl.AddAccessRule($sysRule)
    $acl.AddAccessRule($adminRule)
    Set-Acl -Path $Path -AclObject $acl
}

function Set-PgConfOption([string]$ConfPath, [string]$Key, [string]$Value) {
    $lines = Get-Content $ConfPath
    $pattern = "^\s*#?\s*" + [regex]::Escape($Key) + "\s*="
    $replaced = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) {
            $lines[$i] = "$Key = $Value"
            $replaced = $true
            break
        }
    }
    if (-not $replaced) { $lines += "$Key = $Value" }
    Set-Content -Path $ConfPath -Value $lines -Encoding ASCII
}

Write-Host "==> Preparando directorios en $DataDir..."
New-Item -ItemType Directory -Force -Path $DataDir, $CertsDir, $BackupsDir, $LogsDir | Out-Null
try { Start-Transcript -Path (Join-Path $LogsDir "setup-server.log") -Append | Out-Null } catch { }

try {

# 1. Detener servicios si ya existían (actualización in-place)
foreach ($svcName in @($ApiServiceName, $PgServiceName)) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne "Stopped") {
        Write-Host "==> Deteniendo servicio existente $svcName..."
        Stop-Service -Name $svcName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
}

# 2. Inicializar PostgreSQL aislado en localhost (127.0.0.1)
$esPrimeraVez = -not (Test-Path (Join-Path $PgDataDir "PG_VERSION"))
if ($esPrimeraVez) {
    $pgPassword = New-RandomSecret 32
    Set-Content -Path $PgKeyFile -Value $pgPassword -NoNewline -Encoding ASCII
    Restrict-FileAcl $PgKeyFile

    $tmpPw = Join-Path $DataDir ".pginit.tmp"
    try {
        New-Item -ItemType Directory -Force -Path $PgDataDir | Out-Null
        # Asegurar que initdb.exe (que suelta privilegios de Administrador en Windows) pueda escribir en pgdata y leer el archivo temporal
        $currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        foreach ($targetPath in @($PgDataDir)) {
            $dirAcl = Get-Acl $targetPath
            $userRule = New-Object System.Security.AccessControl.FileSystemAccessRule($currentUser, "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow")
            $sysDirRule = New-Object System.Security.AccessControl.FileSystemAccessRule("NT AUTHORITY\SYSTEM", "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow")
            $dirAcl.AddAccessRule($userRule)
            $dirAcl.AddAccessRule($sysDirRule)
            Set-Acl -Path $targetPath -AclObject $dirAcl
        }
        Set-Content -Path $tmpPw -Value $pgPassword -NoNewline -Encoding ASCII
        Write-Host "==> Inicializando cluster PostgreSQL en $PgDataDir..."
        & (Join-Path $PgBin "initdb.exe") -D $PgDataDir -U postgres -A scram-sha-256 --pwfile=$tmpPw -E UTF8 --locale=C
        if ($LASTEXITCODE -ne 0) { throw "initdb falló con código $LASTEXITCODE" }
    } finally {
        Remove-Item $tmpPw -Force -ErrorAction SilentlyContinue
    }
} else {
    if (-not (Test-Path $PgKeyFile)) {
        throw "Existe pgdata previo pero falta $PgKeyFile."
    }
    $pgPassword = (Get-Content $PgKeyFile -Raw).Trim()
}

# 2.1 Blindar postgresql.conf y pg_hba.conf: SOLO loopback local, nunca red LAN
$pgConf = Join-Path $PgDataDir "postgresql.conf"
Set-PgConfOption $pgConf "listen_addresses" "'127.0.0.1'"
Set-PgConfOption $pgConf "port" "$PgPort"
Set-PgConfOption $pgConf "max_connections" "100"
Set-PgConfOption $pgConf "password_encryption" "'scram-sha-256'"

$pgHba = Join-Path $PgDataDir "pg_hba.conf"
@"
# SafiePOS: acceso estrictamente local (PostgreSQL NO expuesto a la red LAN)
host    all             all             127.0.0.1/32            scram-sha-256
host    all             all             ::1/128                 scram-sha-256
"@ | Set-Content -Path $pgHba -Encoding ASCII

# 2.2 Registrar y arrancar servicio de Windows para PostgreSQL
if (-not (Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue)) {
    Write-Host "==> Registrando servicio de Windows $PgServiceName..."
    & (Join-Path $PgBin "pg_ctl.exe") register -N $PgServiceName -D $PgDataDir -S auto
    if ($LASTEXITCODE -ne 0) { throw "pg_ctl register falló con código $LASTEXITCODE" }
    & sc.exe failure $PgServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
}

Write-Host "==> Iniciando $PgServiceName..."
Start-Service -Name $PgServiceName

# Esperar a que PostgreSQL acepte conexiones en 127.0.0.1:$PgPort
$env:PGPASSWORD = $pgPassword
$pgReady = $false
for ($i = 0; $i -lt 30; $i++) {
    & (Join-Path $PgBin "pg_isready.exe") -h 127.0.0.1 -p $PgPort -U postgres | Out-Null
    if ($LASTEXITCODE -eq 0) { $pgReady = $true; break }
    Start-Sleep -Seconds 1
}
if (-not $pgReady) { throw "PostgreSQL no respondió en 127.0.0.1:$PgPort tras 30 segundos." }

if ($esPrimeraVez) {
    Write-Host "==> Creando base de datos supermercado_erp y aplicando esquema inicial..."
    & (Join-Path $PgBin "createdb.exe") -h 127.0.0.1 -p $PgPort -U postgres supermercado_erp
    if ($LASTEXITCODE -ne 0) { throw "createdb falló con código $LASTEXITCODE" }

    if (Test-Path $SchemaSql) {
        & (Join-Path $PgBin "psql.exe") -h 127.0.0.1 -p $PgPort -U postgres -d supermercado_erp -v ON_ERROR_STOP=1 -f $SchemaSql
        if ($LASTEXITCODE -ne 0) { throw "psql schema.sql falló con código $LASTEXITCODE" }
    }

    if ($LoadDemoData -and (Test-Path $SeedSql)) {
        & (Join-Path $PgBin "psql.exe") -h 127.0.0.1 -p $PgPort -U postgres -d supermercado_erp -v ON_ERROR_STOP=1 -f $SeedSql
        if ($LASTEXITCODE -ne 0) { throw "psql seed_demo.sql falló con código $LASTEXITCODE" }
    }
}
Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue

# 3. Generar certificado TLS HTTPS para LAN (con SAN de hostname + IPs locales)
$upIfIndexes = @(
    Get-NetAdapter -ErrorAction SilentlyContinue |
    Where-Object { $_.Status -eq "Up" } |
    Select-Object -ExpandProperty ifIndex
)
$localIps = @(
    Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object {
        $_.IPAddress -notlike "169.254.*" -and
        $_.IPAddress -ne "127.0.0.1" -and
        ($upIfIndexes.Count -eq 0 -or $upIfIndexes -contains $_.InterfaceIndex)
    } |
    Select-Object -ExpandProperty IPAddress -Unique
)

$certPassword = ""
$jwtKey = ""
if (Test-Path $ServerJson) {
    try {
        $prevCfg = Get-Content $ServerJson -Raw | ConvertFrom-Json
        if ($prevCfg.Jwt.Key) { $jwtKey = $prevCfg.Jwt.Key }
        if ($prevCfg.Server.CertPassword) { $certPassword = $prevCfg.Server.CertPassword }
    } catch { }
}
if ([string]::IsNullOrWhiteSpace($jwtKey)) { $jwtKey = New-RandomSecret 48 }
if ([string]::IsNullOrWhiteSpace($certPassword)) { $certPassword = New-RandomSecret 24 }

if (-not (Test-Path $CertPfxPath)) {
    Write-Host "==> Generando certificado TLS autofirmado para LAN..."
    $dnsNames = @($env:COMPUTERNAME, "localhost")
    $sanParts = @("DNS=$($env:COMPUTERNAME)", "DNS=localhost", "IPAddress=127.0.0.1")
    foreach ($ip in $localIps) { $sanParts += "IPAddress=$ip" }
    $sanExt = "2.5.29.17={text}" + ($sanParts -join "&")

    $cert = New-SelfSignedCertificate `
        -Subject "CN=SafiePOS-Server-$($env:COMPUTERNAME)" `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -KeyExportPolicy Exportable `
        -CertStoreLocation "Cert:\LocalMachine\My" `
        -NotAfter (Get-Date).AddYears(10) `
        -TextExtension @($sanExt)

    $secPwd = ConvertTo-SecureString -String $certPassword -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $CertPfxPath -Password $secPwd | Out-Null
    Export-Certificate -Cert $cert -FilePath $CertCerPath | Out-Null

    # Confiar el certificado en el propio servidor
    Import-Certificate -FilePath $CertCerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null

    $sha256 = $cert.GetCertHashString([System.Security.Cryptography.HashAlgorithmName]::SHA256)
    Set-Content -Path $ThumbPath -Value $sha256 -NoNewline -Encoding ASCII
    Restrict-FileAcl $CertPfxPath
} else {
    $sha256 = (Get-Content $ThumbPath -Raw).Trim()
}

# 4. Escribir server.json seguro en %ProgramData%\SupermercadoERP\server.json
$serverConfig = [ordered]@{
    ConnectionStrings = [ordered]@{
        DefaultConnection = "Host=127.0.0.1;Port=$PgPort;Database=supermercado_erp;Username=postgres;Password=$pgPassword"
    }
    Jwt = [ordered]@{
        Key           = $jwtKey
        Issuer        = "SupermercadoERP"
        Audience      = "SupermercadoERP.Clientes"
        ExpiraMinutos = 480
    }
    Server = [ordered]@{
        HttpsPort    = $HttpsPort
        CertPath     = $CertPfxPath
        CertPassword = $certPassword
    }
}
Write-Utf8NoBom $ServerJson ($serverConfig | ConvertTo-Json -Depth 4)
Restrict-FileAcl $ServerJson

# 4.1 Guardar política operativa elegida en el instalador (la API la aplica al iniciar tras ejecutar migraciones y borra este archivo)
Write-Utf8NoBom (Join-Path $DataDir "pending-install-policy.txt") $PoliticaAnulacionFiadoPagado

# 5. Registrar servicio de Windows para la API
$scBinPathArg = '\"' + $ApiExe + '\" --windows-service'
if (-not (Get-Service -Name $ApiServiceName -ErrorAction SilentlyContinue)) {
    Write-Host "==> Registrando servicio de Windows $ApiServiceName..."
    $proc = Start-Process -FilePath "sc.exe" -ArgumentList "create $ApiServiceName binPath= `"$scBinPathArg`" start= auto depend= $PgServiceName DisplayName= `"SafiePOS API Server`"" -NoNewWindow -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "sc create $ApiServiceName falló con código $($proc.ExitCode)" }
} else {
    $proc = Start-Process -FilePath "sc.exe" -ArgumentList "config $ApiServiceName binPath= `"$scBinPathArg`" start= auto depend= $PgServiceName" -NoNewWindow -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "sc config $ApiServiceName falló con código $($proc.ExitCode)" }
}
& sc.exe description $ApiServiceName "API HTTPS central de SafiePOS para terminales de caja en red local." | Out-Null
& sc.exe failure $ApiServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null

Write-Host "==> Iniciando $ApiServiceName..."
Start-Service -Name $ApiServiceName

# 6. Firewall: abrir SOLO el puerto HTTPS de la API en red privada/dominio (NUNCA PostgreSQL)
Write-Host "==> Configurando regla de Firewall para TCP $HttpsPort (solo API HTTPS)..."
Remove-NetFirewallRule -DisplayName $FwRuleName -ErrorAction SilentlyContinue
New-NetFirewallRule `
    -DisplayName $FwRuleName `
    -Direction Inbound `
    -Action Allow `
    -Protocol TCP `
    -LocalPort $HttpsPort `
    -Profile Private,Domain `
    -Program $ApiExe | Out-Null

# 7. Configurar terminal.json local si el servidor también tiene Desktop instalado
if ($ConfigureLocalTerminal) {
    $userAppData = Join-Path $env:APPDATA "SupermercadoERP"
    New-Item -ItemType Directory -Force -Path $userAppData | Out-Null
    $termJson = [ordered]@{
        SucursalId           = $LocalSucursalId
        NumeroCaja           = $LocalNumeroCaja
        Nombre               = $LocalTerminalNombre
        ApiUrl               = "https://127.0.0.1:$HttpsPort"
        ServerCertThumbprint = $sha256
    }
    Write-Utf8NoBom (Join-Path $userAppData "terminal.json") ($termJson | ConvertTo-Json -Depth 3)
}

# 8. Guardar resumen de conexión para las Cajas
$urls = @($localIps | ForEach-Object { "https://$($_):$HttpsPort" })
if ($urls.Count -eq 0) { $urls = @("https://$($env:COMPUTERNAME):$HttpsPort") }

$resumen = @"
============================================================
SafiePOS — Datos de conexión para instalar las PCs CAJA
============================================================
Servidor: $($env:COMPUTERNAME)
URL(s) HTTPS del servidor:
  $($urls -join "`r`n  ")

Huella TLS SHA-256 (pegar en el instalador de cada Caja):
  $sha256

Certificado público (alternativa para instalar en Windows):
  $CertCerPath

Servicios de Windows configurados:
  - $PgServiceName (PostgreSQL solo en 127.0.0.1:$PgPort, NO expuesto a la red)
  - $ApiServiceName (API HTTPS en puerto $HttpsPort)

Política inicial de anulación de fiados pagados en parte:
  - $PoliticaAnulacionFiadoPagado (editable por ADMIN en Configuración -> Operación de Piso)
============================================================
"@
Write-Utf8NoBom $ResumenPath $resumen

Write-Host "==> Servidor SafiePOS listo. Datos guardados en: $ResumenPath"
} finally {
    try { Stop-Transcript | Out-Null } catch { }
}
