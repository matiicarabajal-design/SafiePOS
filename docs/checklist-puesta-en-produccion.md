# Checklist de Puesta en Producción — SafiePOS (SupermercadoERP)

Guía práctica paso a paso para dejar el sistema listo y verificado en un comercio real (servidor + cajas).

---

## 1. Instalación y despliegue en Windows (Servidor + Cajas)

- [ ] En la máquina de compilación Windows, ejecutar el script unificado (hace `git pull`, publica `win-x64` y compila `SafiePOS.iss` automáticamente):
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\installer\build-windows-installer.ps1
  ```
  El instalador queda listo en `installer\output\SafiePOS-Setup-*.exe`.
- [ ] En la **PC Servidor** (preferiblemente conectada por cable Ethernet + UPS):
  1. Ejecutar el instalador en rol **Servidor**.
  2. Elegir durante el asistente la política de anulación de fiados ya pagados (`ELEGIBLE`, `SALDO_A_FAVOR`, `DEVOLVER_EFECTIVO` o `SOLO_DEVOLUCIONES`).
  3. Verificar que los servicios `SafiePOS-PostgreSQL` (puerto `127.0.0.1:5433`) y `SafiePOS-Api` (HTTPS puerto `5443`) queden en estado *Running* y arranque automático.
  4. Anotar la IP fija del servidor en la LAN y la huella SHA-256 del certificado TLS para vincular las cajas.
- [ ] En cada **PC Caja**:
  1. Ejecutar el instalador en rol **Caja**, apuntando a la IP del servidor (puerto `5443`) y pegando la huella SHA-256.
  2. Asignar un número de terminal único por caja en *Configuración → Terminal / Impresora*.
- [ ] Ver detalles completos en [guia-instalacion-multicaja.md](guia-instalacion-multicaja.md).

---

## 2. Seguridad inicial y equipo de trabajo

- [ ] Ingresar con el usuario `ADMIN` inicial y completar el cambio obligatorio de contraseña.
- [ ] Crear los usuarios reales (`CAJERO`, `SUPERVISOR`, `ADMIN`) en *Más ▾ → Usuarios y Roles*.
- [ ] Pedir a cada `SUPERVISOR` que ingrese y defina su **PIN personal único** desde el botón `Mi PIN` (o asignarlo desde *Usuarios y Roles*).
- [ ] Verificar en *Configuración → Operación de Piso*:
  - Política de venta sin stock (permitir con auditoría o bloquear).
  - Arqueo ciego para cajeros y `Modo Cajero ON/OFF` para `ADMIN`.
  - Tope ARCA de Consumidor Final sin DNI/CUIT (actualizar si cambia la normativa vigente).
  - Política de anulación de fiados pagados en parte.
  - Umbrales del **Monitor de Cajas en Vivo** (`Activa`, `Parada`, `Sin señal`) y **Tope de efectivo en cajón** para sugerir retiros de seguridad.
- [ ] Abrir **Configuración → Puesta en Producción** para ver el **semáforo en vivo** evaluado por el servidor (claves, PINs, ARCA/.pfx, backups locales, carpeta externa, catálogo y esquema BD) y usar los botones **Ir a resolver →** hasta llevar los 7 controles a verde.
- [ ] Usar `? Guía` (el `ADMIN` puede lanzar los recorridos de `CAJERO` y `SUPERVISOR`) para capacitar al equipo en 2 minutos.

---

## 3. Facturación Electrónica ARCA / AFIP (Homologación → Producción)

1. **Preparar certificado digital `.pfx`**:
   - Generar clave privada y CSR para el CUIT del comercio, subir el CSR en ARCA (WSASS para Homologación / Administración de Certificados Digitales para Producción), asociar el servicio `wsfe` (Facturación Electrónica) y exportar el `.pfx` con contraseña.
   - Copiar el `.pfx` a una carpeta protegida en el servidor (ej. `C:\ProgramData\SafiePOS\certs\`).
2. **Validar primero en `HOMOLOGACION`** (*Más ▾ → Facturación ARCA / AFIP*):
   - Cargar Razón Social, CUIT, Condición IVA, Punto de Venta habilitado para Web Services, ruta al `.pfx` y contraseña, y presionar **Guardar Configuración Fiscal**.
   - Presionar **Probar conexión ARCA y .pfx**: verifica en 1 clic que el certificado sea válido, muestra su vencimiento en días, prueba la autenticación WSAA y consulta el último comprobante autorizado en el Punto de Venta.
   - Seleccionar modo `HOMOLOGACION` y guardar.
   - Emitir y verificar:
     - [ ] Factura **A** (a receptor Responsable Inscripto con CUIT) y Factura **B** (a Consumidor Final / Monotributo), o **C** si el emisor es Monotributista.
     - [ ] Venta mixta con productos al **21%**, **10,5%** y **exentos (0%)** + **descuento general**.
     - [ ] **Nota de Crédito parcial** sobre un ítem puntual (verificar alícuota real en ARCA) y **Nota de Crédito por anulación total**.
     - [ ] Escanear el **código QR** impreso en el ticket / factura A4 y validar que abra el comprobante en ARCA.
     - [ ] Exportar **Libro IVA Ventas (CSV)** desde *Más ▾ → Reportes → Rentabilidad e IVA* y revisarlo con el contador (verificando ventas y Notas de Crédito).
3. **Pasar a `PRODUCCION`**:
   - Cambiar el `.pfx` al certificado de Producción, configurar el Punto de Venta productivo y cambiar el modo a `PRODUCCION`.
   - Confirmar que desaparezca el cartel rojo/amarillo de modo pruebas en la barra superior.

---

## 4. Periféricos físicos en cada caja

- [ ] **Impresora térmica ESC/POS**: configurar nombre/puerto y ancho (58mm u 80mm) en *Configuración → Terminal / Impresora* e imprimir un ticket de prueba.
- [ ] **Cajón de dinero**: confirmar que abra al cobrar en efectivo y que la apertura manual quede auditada.
- [ ] **Lector de códigos de barras**: escanear EAN-13, EAN-8, bultos/packs y etiquetas pesables de balanza (`20...`).
- [ ] **Balanza** (si aplica): validar lectura serial o etiquetas pesables con productos reales.
- [ ] **Visor cliente (2da pantalla)**: abrir y verificar totales, ítems y vuelto en tiempo real.
- [ ] **Mercado Pago QR** (si aplica): cargar credenciales en *Configuración → Mercado Pago QR* y cobrar una venta de prueba de monto mínimo.

---

## 5. Backups, recuperación y prueba de volumen

- [ ] Configurar la **carpeta externa de backups** (pendrive, disco externo, NAS o carpeta sincronizada) en *Configuración → Operación de Piso*.
- [ ] Ejecutar un backup manual desde *Configuración → Mantenimiento y Backups*, verificar su integridad `.sha256` y confirmar que se haya replicado en la carpeta externa.
- [ ] Realizar al menos **un simulacro completo de restauración** usando `restore-server.ps1` en una PC de prueba (y verificar que levante la API y aparezcan todas las ventas y usuarios).
- [ ] Cargar el catálogo real del local (5.000–15.000 productos vía importación CSV en *Productos*) y verificar tiempos de búsqueda y escaneo en caja.
- [ ] Red, energía y prueba de Modo Offline: confirmar IP fija + cableado Ethernet + UPS en la PC Servidor. Hacer una prueba controlada desconectando la red de una Caja con turno abierto, cobrar 1 venta en Modo Offline (ticket provisorio sin CAE), reconectar y verificar la sincronización automática.

---

## 6. Actualizaciones futuras en producción (Upgrade seguro in-place)

El instalador `SafiePOS-Setup-1.2.0.exe` (y posteriores) soporta actualizaciones directamente encima de una instalación en funcionamiento sin perder datos ni periféricos:

1. **En la PC Servidor**:
   - Ejecutar el nuevo instalador en rol **Servidor** (el asistente lo preselecciona automáticamente al detectar `server.json`).
   - Antes de copiar los binarios nuevos, el instalador intenta un respaldo automático (`backup-server.ps1`) y detiene limpiamente `SafiePOS-Api` y `SafiePOS-PostgreSQL`.
   - Al terminar la copia, `setup-server.ps1` reinicia ambos servicios y la API ejecuta de forma automática e idempotente las migraciones SQL nuevas sin tocar `pgdata`, certificados ni configuración fiscal.
2. **En cada PC Caja**:
   - Cerrar SafiePOS y ejecutar el nuevo instalador en rol **Caja**.
   - El asistente precarga la URL HTTPS, huella SHA-256 y número de caja existentes, y **preserva intacta** la configuración local de impresora, balanza y Mercado Pago QR en `terminal.json`.
