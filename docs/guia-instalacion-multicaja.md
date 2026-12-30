# Guía de Instalación y Operación Multicaja — SafiePOS (SupermercadoERP)

Guía paso a paso para desplegar **SafiePOS** en un supermercado con **1 PC Servidor central** y **~10 PCs Caja** compartiendo una única base de datos PostgreSQL.

---

## 1. Arquitectura de red recomendada

```
  [ Caja 1 ] ──┐
  [ Caja 2 ] ──┼── Red LAN Ethernet (HTTPS puerto 5443) ──▶ [ PC SERVIDOR ]
      ...      │                                              ├─ Servicio Windows: SafiePOS-Api (HTTPS :5443)
  [ Caja 10 ] ─┘                                              ├─ Servicio Windows: SafiePOS-PostgreSQL (127.0.0.1:5433)
                                                              └─ Backups diarios → Local + Copia externa (NAS / Disco / Nube)
```

### Requisitos previos
- **PC Servidor (1 unidad):**
  - Windows 10/11 Pro o Windows Server (64 bits), mínimo 8 GB RAM (recomendado 16 GB), SSD, **UPS (estabilizador con batería)**.
  - Conectada por **cable Ethernet** al switch del local con **IP fija (estática)** en la red local (ej. `192.168.1.10`), asignada en el router (reserva DHCP por MAC) o en Windows.
  - Perfil de red de Windows configurado como **Red privada** (no "Pública"), para que la regla de firewall permita el acceso desde las cajas de la LAN.
- **PCs Caja (~10 unidades):**
  - Windows 10/11 (64 bits), 4 GB+ RAM, conexión Ethernet al mismo switch/subred que el Servidor.
  - Cada PC tendrá asignado un **Número de Caja único** (`1`, `2`, ..., `10`) dentro de la sucursal.
- **Seguridad de red:**
  - El único puerto abierto hacia la LAN en el Servidor es **TCP 5443 (HTTPS de la API)**.
  - **PostgreSQL escucha exclusivamente en `127.0.0.1:5433`** con autenticación `scram-sha-256` y **NO** tiene puerto abierto en el Firewall.

---

## 2. Paso 1 — Instalar la PC Servidor

1. Copiá el instalador `SafiePOS-Setup-1.1.0.exe` a la PC Servidor y ejecutalo **como Administrador**.
2. En **Tipo de instalación**, elegí:
   - **`Servidor — PC principal (PostgreSQL local + API HTTPS como servicios de Windows)`**.
3. En **Tareas adicionales**:
   - Marcá *"Instalar también el programa SafiePOS en esta PC Servidor"* si querés usar la PC Servidor para administración, stock o caja local (quedará conectada a `https://127.0.0.1:5443`).
   - Dejá **desmarcada** *"Cargar datos de demostración"* en un supermercado real en producción.
4. En **Configuración del Servidor**, confirmá los puertos por defecto:
   - Puerto HTTPS API (LAN): **`5443`**
   - Puerto interno PostgreSQL (solo `127.0.0.1`): **`5433`**
5. Finalizá el asistente. Automáticamente se ejecuta `setup-server.ps1` y deja listo:
   - Servicio Windows **`SafiePOS-PostgreSQL`** (inicio automático, reinicio automático ante fallos, escuchando solo en `127.0.0.1:5433`).
   - Servicio Windows **`SafiePOS-Api`** (inicio automático, depende de PostgreSQL, reinicio automático ante fallos, escuchando HTTPS en `0.0.0.0:5443`).
   - Certificado TLS autofirmado con SAN de hostname + IPs locales en `C:\ProgramData\SupermercadoERP\certs\`.
   - Configuración segura con permisos NTFS restringidos (`SYSTEM` + `Administrators`) en `C:\ProgramData\SupermercadoERP\server.json`.
   - Regla de Firewall `SafiePOS API HTTPS (LAN)` solo para TCP `5443`.
6. Al terminar, se abrirá el archivo:
   ```
   C:\ProgramData\SupermercadoERP\datos-conexion-cajas.txt
   ```
   **Anotá o copiá en un pendrive dos datos de ese archivo:**
   - La **URL HTTPS del servidor** (ej. `https://192.168.1.10:5443`).
   - La **Huella TLS SHA-256** (64 caracteres hexadecimales).

### Verificación rápida en el Servidor
Abrí PowerShell como Administrador y comprobá:
```powershell
Get-Service SafiePOS-PostgreSQL, SafiePOS-Api
Test-NetConnection -ComputerName 127.0.0.1 -Port 5443
```
Ambos servicios deben mostrar estado **`Running`**. Además, desde cualquier otra PC de la red, un intento de conexión al puerto `5433` debe fallar (confirmando que PostgreSQL no está expuesto a la red).

---

## 3. Paso 2 — Instalar cada PC Caja (1 a 10)

Repetí este proceso en cada una de las ~10 PCs de mostrador:

1. Ejecutá `SafiePOS-Setup-1.1.0.exe` en la PC Caja.
2. En **Tipo de instalación**, elegí:
   - **`Caja — Terminal de mostrador (solo el programa, conectado al Servidor por HTTPS)`**.
   - *(Esta opción NO instala PostgreSQL ni la API en la Caja).*
3. En **Conexión al Servidor**, ingresá los datos de `datos-conexion-cajas.txt`:
   - **URL del Servidor:** `https://192.168.1.10:5443` (usando la IP fija real de tu Servidor).
   - **Huella TLS SHA-256:** pegá los 64 caracteres hexadecimales del Servidor.
     *(Alternativa: si preferís instalar `server.cer` en `Equipo local → Entidades de certificación raíz de confianza` de cada Caja, podés dejar la huella vacía).*
4. En **Configuración de Terminal**, completá:
   - **Sucursal ID:** `1` (igual en todas las cajas del mismo local).
   - **Número de Caja:** un número **distinto para cada PC** (`1`, `2`, `3`, ..., `10`).
   - **Nombre visible:** ej. `Caja 1`, `Caja 2`, ..., `Caja 10`.
5. Finalizá e iniciá **SafiePOS**.
   - Si no aparece ningún banner rojo de desconexión y muestra la pantalla de Login/Setup, la Caja ya está hablando por HTTPS con la base de datos central del Servidor.

### Configuración de periféricos en cada Caja
Una vez iniciada sesión como ADMIN, abrí **Configuración → Terminal e Impresora** para configurar la impresora térmica ESC/POS, cajón de dinero y balanza de esa terminal puntual (se guardan en `%APPDATA%\SupermercadoERP\terminal.json` local de cada Caja). También podés usar el botón **Probar servidor** para verificar la conexión HTTPS en cualquier momento.

---

## 4. Paso 3 — Primer inicio, usuarios y facturación ARCA

1. **Primer usuario Administrador:** al abrir SafiePOS por primera vez aparecerá la pantalla **Configuración Inicial**. Creá el usuario `admin` con una contraseña fuerte (**mínimo 8 caracteres, incluyendo letras y números**).
2. **Alta de Supervisores y Cajeros:** desde **Usuarios**, creá una cuenta personal para cada cajero y supervisor con contraseña temporal.
   - Al iniciar sesión por primera vez (o cuando un ADMIN resetea su clave), **SafiePOS obliga a cada usuario a elegir su propia contraseña personal**.
   - **Importante:** no compartir usuarios entre cajeros; la base de datos y la API impiden que un mismo número de caja se abra dos veces y que un cajero registre ventas en la caja abierta por otro.
3. **PIN de Supervisor:** en **Configuración → Seguridad y PIN**, cada ADMIN/SUPERVISOR debe configurar su PIN numérico (4–10 dígitos) para autorizar descuentos > 10%, quita de ítems y egresos de caja.
4. **Facturación ARCA / AFIP:**
   - Mientras el módulo fiscal esté en modo **`SIMULADO`**, la barra superior mostrará un aviso permanente y los comprobantes saldrán marcados como **`DOCUMENTO NO VÁLIDO COMO FACTURA`**.
   - Para pasar a producción:
     1. Colocá el certificado `.pfx` emitido por ARCA en una carpeta protegida del **Servidor** (ej. `C:\ProgramData\SupermercadoERP\certs\arca_prod.pfx`).
     2. En **Facturación ARCA → Configuración Emisor**, cargá Razón Social, CUIT, Condición frente al IVA, Punto de Venta, ruta al `.pfx` (ruta local del Servidor), contraseña del `.pfx` (se cifra con Data Protection) y probá primero en **`HOMOLOGACION`** antes de cambiar a **`PRODUCCION`**.

---

## 5. Paso 4 — Backups automáticos fuera del servidor y restauración

### Activar copia externa (obligatorio en producción)
Por defecto, el Servidor genera un respaldo diario automático en `C:\ProgramData\SupermercadoERP\backups\` (con archivo `.sha256` de verificación y retención de los últimos 14).

Para que un fallo de disco, robo o incendio del Servidor no destruya los datos:
1. Conectá un **disco externo / NAS en red** (ej. `\\NAS-LOCAL\BackupsSafiePOS` con permisos para la cuenta de servicio o carpeta sincronizada con Google Drive / OneDrive / Backblaze en otro equipo).
2. En **Configuración → Operación de Piso**, completá **Carpeta externa de copia de backups** con esa ruta y guardá.
3. En **Configuración → Backups automáticos**, presioná **Generar backup ahora** y confirmá en el mensaje que aparezca:
   `Copiado y verificado fuera del servidor (...)`.
4. *(Opcional — respaldo programado extra vía Programador de Tareas de Windows)*: podés programar `C:\Program Files\SafiePOS\scripts\backup-server.ps1` (por ejemplo al mediodía y al cierre):
   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\SafiePOS\scripts\backup-server.ps1" -ExternalBackupDir "\\NAS-LOCAL\BackupsSafiePOS"
   ```

### Procedimiento de restauración ante desastres
- **Desde la app (ADMIN):** ir a **Configuración → Backups automáticos**, presionar **Verificar** (valida cabecera SQL + hash SHA-256) y luego **Restaurar**. Antes de sobrescribir, SafiePOS hace un respaldo preventivo automático y, si falla la restauración, revierte al respaldo preventivo.
- **Desde línea de comandos en el Servidor (si la app no arranca o tras reinstalar el Servidor):**
  ```powershell
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\SafiePOS\scripts\restore-server.ps1" -BackupFile "\\NAS-LOCAL\BackupsSafiePOS\backup_YYYYMMDD_HHMMSS.sql"
  ```
  El script verifica el `.sha256`, detiene `SafiePOS-Api`, limpia y restaura la base en PostgreSQL, y reinicia `SafiePOS-Api` (que aplica cualquier migración pendiente automáticamente).

---

## 6. Checklist post-instalación y solución de problemas

### Checklist antes de abrir al público
- [ ] En el Servidor: servicios `SafiePOS-PostgreSQL` y `SafiePOS-Api` en `Running` (comprobado tras reiniciar Windows).
- [ ] Desde una Caja: `Test-NetConnection <IP-SERVIDOR> -Port 5443` da `True`, y `-Port 5433` da `False`.
- [ ] Las 10 Cajas tienen números de caja distintos (`1..10`) y ven los mismos productos y stock en tiempo real.
- [ ] Cada usuario inició sesión y cambió su contraseña personal.
- [ ] Se probó una venta real, devolución, arqueo y cierre de caja.
- [ ] Se generó un backup manual, se verificó la copia en la carpeta externa fuera del servidor y se probó el botón **Verificar**.
- [ ] Modo ARCA verificado (`PRODUCCION` con CAE real si ya facturan electrónicamente).

### Problemas comunes
| Síntoma | Causa probable | Solución |
|---|---|---|
| Banner rojo **SIN CONEXIÓN CON EL SERVIDOR** en una Caja | Cable/switch caído, IP del Servidor cambió o firewall en perfil "Público" | Verificar IP fija del Servidor, red en perfil "Privado" y estado del servicio `SafiePOS-Api`. La venta en curso queda protegida con `IdempotencyKey` para reintentar sin duplicar. |
| Error TLS/certificado al conectar una Caja | Huella SHA-256 mal copiada o regenerada | Revisar `C:\ProgramData\SupermercadoERP\certs\thumbprint.txt` en el Servidor y actualizarla en **Configuración → Terminal e Impresora** de la Caja. |
| *"La terminal Caja #N ya está abierta"* | Dos PCs tienen el mismo `NumeroCaja` en `terminal.json`, o el turno anterior no se cerró | Verificar que cada PC tenga un `NumeroCaja` único; si era un turno anterior de esa misma PC, el cajero anterior o un ADMIN debe cerrar la caja. |
| *"No podés registrar ventas en la caja porque fue abierta por otro cajero"* | Un cajero inició sesión en una PC donde quedó abierto el turno de otro cajero | Cerrar el turno del cajero anterior (él mismo o un ADMIN) y abrir un turno nuevo. |
| Cambió la IP del Servidor | No tenía reserva DHCP/IP fija | Fijar la IP del Servidor; si cambió permanentemente, regenerar el cert borrando `certs\server.pfx` y re-ejecutando `setup-server.ps1`, luego actualizar URL y huella en las Cajas. |
