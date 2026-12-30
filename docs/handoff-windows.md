# Handoff para pruebas en Windows — SafiePOS (SupermercadoERP)

Este documento resume el estado actual del proyecto tras completar las **Fases 1 a 4** (preparación para supermercado argentino de ~10 cajas compartiendo una única base PostgreSQL) para continuar las pruebas y ajustes directamente en **Windows**.

---

## 1. Estado actual y qué ya se completó (93/93 tests OK en Linux)

### Fase 1 — Seguridad
- Se eliminó `SupermercadoERP.Api/appsettings.Development.json` del repositorio (ignorado en `.gitignore` y excluido de publicación en `SupermercadoERP.Api.csproj`); se agregó plantilla segura `SupermercadoERP.Api/appsettings.Development.example.json`.
- Validación estricta de `Jwt:Key` al iniciar la API (`SupermercadoERP.Application/Auth/PasswordPolicy.cs` → `JwtConfigValidator` en `Program.cs`): mínimo 32 bytes, rechaza placeholders y la clave vieja filtrada.
- Mínimo de contraseña subido de 4 a **8 caracteres (letras y números)** en API (`PasswordPolicy`) y Desktop (`PasswordPolicyHelper`).
- **Cambio obligatorio de contraseña por usuario** (`debe_cambiar_password` en `usuarios`, `POST /api/v1/auth/cambiar-mi-password`, pantalla bloqueante `SupermercadoERP.Desktop/Views/Panels/CambiarPasswordView.axaml`).
- **Pendiente operativo del usuario:** rotar la contraseña vieja de PostgreSQL del usuario `mati` (`1298`) y la `Jwt:Key` vieja que quedaron en el commit inicial `ddb328d`.

### Fase 2 — Multicaja
- **Migración `020_multicaja_y_cambio_password.sql`:** índices únicos parciales `ux_cajas_terminal_abierta` y `ux_cajas_usuario_abierta` + columna `usuarios.debe_cambiar_password` (marcando usuarios existentes como `TRUE`).
- **Propiedad de caja en backend:** `VentaRepository.RegistrarVentaAsync` bloquea la caja (`FOR SHARE`) y exige que `cajas.usuario_id == dto.UsuarioId` (devuelve `403` si un cajero intenta vender en la caja de otro) y `cajas.sucursal_id == dto.SucursalId`. `CajasController.Abrir` traduce `23505` concurrente a `409 Conflict`.
- **Servicios de Windows + HTTPS LAN + PostgreSQL aislado:**
  - `SupermercadoERP.Api/Hosting/WindowsServiceLifetime.cs` (`--windows-service` sin NuGet extra) y `ServerPaths.cs` (`%ProgramData%\SupermercadoERP\` en servicio Windows).
  - `Program.cs`: Kestrel HTTPS en LAN (`Server:HttpsPort`, `Server:CertPath`, `Server:CertPassword`, TLS 1.2/1.3).
  - `installer/scripts/setup-server.ps1` y `uninstall-server.ps1`: PostgreSQL solo en `127.0.0.1:5433` (`scram-sha-256`, NO expuesto a la red), servicios `SafiePOS-PostgreSQL` y `SafiePOS-Api`, certificado TLS autofirmado con SAN, Firewall solo para TCP `5443` y resumen en `C:\ProgramData\SupermercadoERP\datos-conexion-cajas.txt`.
- **Instalador unificado (`installer/SafiePOS.iss` + `scripts/build-installer.sh`):** pregunta rol **Servidor** vs **Caja** (en Caja instala solo Desktop apuntando por HTTPS al Servidor con pinning TLS SHA-256 en `terminal.json`, sin `ipc://local`).
- **Resiliencia de red en Desktop:** monitor `/api/v1/health` + banners visibles de desconexión y de venta pendiente (`MainWindowViewModel.Conexion.cs`, `MainWindow.axaml`), persistencia de `VentaIdempotencyKey` y `PagosCombinados` en `PosStatePersistenceService.cs`.
- **Diseño modo offline (sin implementar):** `docs/diseno-modo-offline.md`.

### Fase 3 — Consistencia
- **Migración `021_pagos_vuelto_y_fiscal_fix.sql`:** `ventas.monto_recibido` / `ventas.vuelto`, corrección de `uq_comprobante_venta_activo` (agregando `comprobante_asociado_id IS NULL`), `uq_comprobante_nc_anulacion_activo`, `uq_comprobante_pv_tipo_nro` parcial (`WHERE resultado IN ('PENDIENTE', 'APROBADO')`), `cae VARCHAR(40)`, y `ventas_estado_fiscal_check` incluyendo `'ANULADA_NC'`.
- **Pagos y arqueo:** `VentaRepository` y `PosCalculationService.ValidarPagos` rechazan pagos no-efectivo > total y guardan el efectivo neto de vuelto en `pagos.monto` para que el arqueo nunca sume el vuelto de más.
- **ARCA blindado y modo `SIMULADO` inconfundible:** `IAfipSoapTransport` con timeout acotado, corrección de `devolucion_id` para múltiples NC parciales, rechazos definitivos (`AfipRechazoException`) no reintentados en bucle, `SIMULADO` sin CAE numérico ni QR oficial de AFIP, tickets térmico/A4 marcados como `DOCUMENTO NO VÁLIDO COMO FACTURA` y banner permanente en el header del POS.

### Fase 4 — Operación
- `BackupService`: genera `.sha256`, replica y verifica copia fuera del servidor (`backup_carpeta_externa`), persiste `backup-status.json`. Scripts Windows: `installer/scripts/backup-server.ps1` y `restore-server.ps1`.
- Guía operativa completa: `docs/guia-instalacion-multicaja.md`.
- **Tests contra PostgreSQL real pasando (93/93):** incluye concurrencia del mismo producto, pagos/vuelto/arqueo, anulaciones, devoluciones, cuenta corriente, ARCA ante cortes/demoras/reintentos, backup/copia externa/restauración real y prueba de carga real de 10 cajas simultáneas sobre HTTPS + PostgreSQL (200/200 ventas en 0,77 s, p95 = 54,3 ms, 0 errores, diferencia de arqueo $0,00).

---

## 2. Checklist de verificación en Windows (actualizado)

1. **Compilar el instalador en Windows — ✅ VERIFICADO:**
   - Publicados `SupermercadoERP.Api` y `SupermercadoERP.Desktop` (`win-x64`, autocontenidos, sin `appsettings.Development.json` ni `.pdb`) en `publish\win-x64\api` y `publish\win-x64\desktop`.
   - Compilado `installer\SafiePOS.iss` con Inno Setup `ISCC.exe` 6.7.4 (`0 errores`, `0 warnings`, salida `installer\output\SafiePOS-Setup-1.1.0.exe`).
   - Corregidas incompatibilidades de Windows PowerShell 5.1 en `setup-server.ps1` (`RandomNumberGenerator::Create()`, detección de IPs activas vía `Get-NetAdapter`, quoting de `sc.exe binPath=`, permisos previos en `pgdata` para `initdb.exe`, UTF-8 sin BOM y transcript en `logs\setup-server.log`).
   - Corregido formateo `es-AR` en `Desktop/Program.cs` y `CustomerDisplayViewModel.cs` + soporte de `installer\pgsql\bin` en `PostgresTestDatabase.cs`.
   - **94/94 tests pasando en Windows** contra PostgreSQL 17.2 real (incluyendo nuevo test de PIN individual sin colisiones, asignación por ADMIN y auditoría completa con caja/terminal e IP).
2. **Instalación en modo Servidor (PC Windows) — ✅ VERIFICADO (falta solo prueba de reinicio físico):**
   - Servicios `SafiePOS-PostgreSQL` (`127.0.0.1:5433`, solo loopback) y `SafiePOS-Api` (`HTTPS :5443`, dependencia de PostgreSQL, `AUTO_START`) en `Running`.
   - Certificado TLS autofirmado con SAN de hostname + IP LAN (`TLS 1.3`, huella SHA-256 verificada), `/api/v1/health` respondiendo `HTTP 200`, regla de Firewall `SafiePOS API HTTPS (LAN)` solo TCP `5443` (`Private, Domain`), puerto `5433` rechazado por IP LAN, y ACL NTFS restringida en `server.json`, `pg.key` y `certs\server.pfx`.
   - **Pendiente manual:** reiniciar Windows para confirmar el arranque automático tras un reboot completo *(la actualización in-place de `SafiePOS-Setup-1.1.0.exe` y el cambio de red `Ethernet` a `Private` ya fueron verificados sin pérdida de datos)*.
3. **Instalación en modo Caja (segunda PC Windows) — ⏳ PENDIENTE EN OTRA PC FÍSICA:**
   - Validación en vivo de cliente HTTPS + pinning SHA-256 + guardas `401` verificada contra `https://192.168.101.7:5443`, y flujo multicaja/concurrencia/idempotencia/arqueo/PIN verificado en los 94 tests reales.
   - **Pendiente manual:** ejecutar `SafiePOS-Setup-1.1.0.exe` en modo **Caja** en 1 o 2 PCs Windows de la LAN y probar corte físico de cable Ethernet durante un cobro.
4. **Backups y restauración en Windows — ✅ VERIFICADO EN PRODUCCIÓN LOCAL:**
   - Ejecutados en vivo como Administrador `backup-server.ps1` (copia externa con `.sha256` verificado) y `restore-server.ps1` contra `C:\ProgramData\SupermercadoERP`, confirmando `SafiePOS-Api` en `Running`, `/api/v1/health` HTTP `200` y 0 pérdida de datos (además de la prueba de rechazo de backup alterado).
5. **Hardware real y ARCA Homologación — ⏳ PENDIENTE OPERATIVO:**
   - Impresora térmica ESC/POS, cajón de dinero, lector de código de barras y balanza.
   - Cuando esté disponible el certificado `.pfx` de Homologación ARCA, probar factura + NC + QR real antes de pasar a `PRODUCCION` (por defecto todo arranca en `SIMULADO`, sin enviar nada a ARCA).
