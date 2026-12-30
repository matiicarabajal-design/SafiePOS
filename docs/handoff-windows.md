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

## 2. Checklist de lo que falta verificar en Windows

1. **Compilar el instalador en Windows:**
   - Publicar `SupermercadoERP.Api` y `SupermercadoERP.Desktop` para `win-x64` en `publish\win-x64\api` y `publish\win-x64\desktop`.
   - Compilar `installer\SafiePOS.iss` con Inno Setup (`ISCC.exe`) y verificar que no haya errores de Pascal Script ni rutas.
2. **Probar instalación en modo Servidor (PC Windows):**
   - Ejecutar el instalador como Administrador eligiendo **Servidor**.
   - Verificar que `setup-server.ps1` termina sin errores, crea `C:\ProgramData\SupermercadoERP\datos-conexion-cajas.txt`, y deja en `Running` los servicios `SafiePOS-PostgreSQL` y `SafiePOS-Api`.
   - Reiniciar Windows y confirmar que ambos servicios arrancan solos.
   - Confirmar desde otra PC en la LAN: puerto `5443` accesible, puerto `5433` (PostgreSQL) inaccesible.
3. **Probar instalación en modo Caja (1 o 2 PCs Windows):**
   - Elegir **Caja**, cargar URL `https://<IP-SERVIDOR>:5443` y huella SHA-256 del Servidor, y asignar números de caja distintos (`1`, `2`).
   - Confirmar que en la Caja NO se instaló ni PostgreSQL ni API y que ambas cajas comparten la misma base en tiempo real.
   - Probar en UI: setup inicial, creación de cajero, cambio obligatorio de contraseña, intento de abrir el mismo número de caja desde dos PCs, venta con pagos combinados + vuelto + arqueo, y desconexión temporal del cable de red durante un cobro.
4. **Probar backups y restauración en Windows:**
   - Configurar `backup_carpeta_externa` (disco externo / carpeta compartida) y probar `backup-server.ps1` y `restore-server.ps1`.
5. **Probar hardware real y ARCA Homologación:**
   - Impresora térmica ESC/POS, cajón de dinero, lector de código de barras y balanza.
   - Cuando esté disponible el certificado `.pfx` de Homologación ARCA, probar factura + NC + QR real antes de pasar a `PRODUCCION` (por defecto todo arranca en `SIMULADO`, sin enviar nada a ARCA).
