<div align="center">
  <img src="SupermercadoERP.Desktop/Assets/safiepos-logo.png" alt="SafiePOS Logo" width="128" />

  <h1>SafiePOS · SupermercadoERP</h1>

  <p>
    <strong>Sistema integral de Punto de Venta (POS) y ERP multicaja para supermercados, autoservicios y comercios minoristas de Argentina.</strong>
  </p>

  <p>
    <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Avalonia%20UI-12.1-8B44AC?style=flat-square" alt="Avalonia UI 12" />
    <img src="https://img.shields.io/badge/PostgreSQL-Npgsql-4169E1?style=flat-square&logo=postgresql&logoColor=white" alt="PostgreSQL" />
    <img src="https://img.shields.io/badge/ARCA%20%2F%20AFIP-WSFEv1-059669?style=flat-square" alt="ARCA AFIP" />
    <img src="https://img.shields.io/badge/Tests-138%20passing-10B981?style=flat-square" alt="Tests" />
    <img src="https://img.shields.io/badge/Migraciones-001..031-0284C7?style=flat-square" alt="Migraciones SQL" />
    <img src="https://img.shields.io/badge/Platform-Linux%20%7C%20Windows-334155?style=flat-square" alt="Linux & Windows" />
  </p>
</div>

---

## Descripción general

**SafiePOS (SupermercadoERP)** es una aplicación de escritorio multiplataforma (Linux y Windows) con backend **ASP.NET Core + PostgreSQL**, diseñada para operar en **una o múltiples cajas simultáneas** las 24 horas con respuesta instantánea, control de stock real, trazabilidad antifraude, capacitación guiada por rol y facturación electrónica argentina (**ARCA / AFIP**).

Puede funcionar tanto en **modo autónomo local** (IPC/Unix Socket o Named Pipe) como en **arquitectura multicaja cliente-servidor sobre HTTPS (TLS 1.2/1.3 con pinning SHA-256)** instalada como servicios nativos de Windows (`SafiePOS-PostgreSQL` + `SafiePOS-Api`). Incluye interfaz moderna en modo **Claro** y **Oscuro** con cultura argentina (`es-AR`).

---

## Capturas de pantalla

### Punto de Venta (POS) — Modo Oscuro y Modo Claro 24/7
Operación rápida en caja con lector de código de barras, productos pesables, accesos rápidos sin código, billetes rápidos, cálculo de vuelto, QR dinámico de Mercado Pago y botones de balanza / espera (`F6`) / cobro (`F8`).

| Modo Oscuro (Cobro en Efectivo y Vuelto) | Modo Claro (Cobro con QR Mercado Pago) |
| :---: | :---: |
| ![POS Modo Oscuro](docs/screenshots/02-pos-oscuro.png) | ![POS Modo Claro](docs/screenshots/03-pos-claro.png) |

### Dashboard Ejecutivo Interactivo y Gestión de Productos
Panel gerencial en tiempo real con tarjetas y chips antifraude clickeables (llevan directo a Lotes, Reposición, Ventas o Auditoría filtrada), junto a modales unificados para catálogo, precios, promociones, vencimientos y códigos alternativos.

| Dashboard Ejecutivo (Admin) | Gestión de Productos, Precios y Lotes |
| :---: | :---: |
| ![Dashboard Ejecutivo](docs/screenshots/04-dashboard.png) | ![Gestión de Productos](docs/screenshots/05-gestion.png) |

### Acceso por Turno y Visor de Cliente (Segunda Pantalla)
Ingreso seguro por rol (`ADMIN`, `SUPERVISOR`, `CAJERO`) con cambio obligatorio de contraseña en primer ingreso, visita guiada interactiva por rol y segunda pantalla orientada al cliente mostrando cada artículo escaneado, ahorros y total en vivo.

| Inicio de Sesión | Visor de Cliente (2da Pantalla) |
| :---: | :---: |
| ![Login SafiePOS](docs/screenshots/01-login.png) | ![Visor de Cliente](docs/screenshots/06-visor-cliente.png) |

---

## Funcionalidades principales

### Punto de Venta (POS), Back-Office Ejecutivo y Multicaja
- **Back-Office por rol (`ADMIN` Ejecutivo + `SUPERVISOR` Operativo) y POS directo para `CAJERO`**:
  - `ADMIN` opera por defecto en su Back-Office Ejecutivo (Dashboard con alertas tempranas, Reportes, Auditoría, ARCA, Usuarios y Configuración), con el switch **`Modo Cajero ON/OFF`** (OFF por defecto, persistido en PostgreSQL) por si necesita cubrir caja.
  - `SUPERVISOR` ingresa directo a su **Panel Operativo de Turno** (cajas abiertas, stock bajo, vencimientos y contracargos — sin métricas financieras sensibles de gerencia) y tiene el botón **`Abrir POS / Caja`** siempre disponible en 1 clic para cubrir horas pico.
  - `CAJERO` ingresa directo al terminal POS rápido.
- **Diseño corporativo `Slate & Teal Precision` con revelación progresiva (Claro y Oscuro 24/7)**: POS ultra-limpio (Cliente compacto, Lista de precios oculta si hay 1 sola, Balanza/QR MP condicionales, accesos rápidos sin código configurables), Stock físico unificado (Movimientos, Lotes, Reposición e Inventario), Productos ordenado en 5 secciones y Promociones + Combos + Tarjetas en un solo módulo.
- **Monitor de Cajas en Vivo (multicaja en tiempo real)**: desde el Panel Operativo (`SUPERVISOR`) y el Dashboard Ejecutivo (`ADMIN`) se ven todas las cajas/terminales en vivo con 5 estados evaluados en el servidor (`ACTIVA`, `LIBRE`, `PARADA`, `SIN CONEXIÓN`, `CERRADA`), alerta automática de **retiro de efectivo sugerido** por tope en cajón, cajero de turno, ítems en carrito, tickets del turno, último cobro, acceso en 1 clic al arqueo y umbrales configurables en *Configuración -> Operación de Piso*.
- **Modo Offline en Cajas (SQLite local + Delta Sync + Cola FIFO)**: ante cortes de red con turno abierto, la caja sigue cobrando con caché local, emite `COMPROBANTE PROVISORIO (MODO OFFLINE)` sin CAE, bloquea el cierre hasta vaciar la cola y sincroniza automáticamente al reconectar con idempotencia estricta, auditoría de diferencias y conciliación de conflictos.
- **Combos y Promociones Cruzadas (`Mix & Match`)**: soporte nativo para *3×2 combinando sabores/productos*, *Combos precio fijo* (ej. Fernet + Coca) y *2da unidad al X%* evaluados automáticamente en el POS junto con promociones bancarias por tarjeta.
- **Cuenta Corriente con imputación por comprobante**: cobro en 1 clic con imputación FIFO automática por defecto + opción desplegable para imputar pagos parciales a facturas específicas.
- **Escaneo y buscadores paginados en servidor (10.000+ productos y miles de ventas)**: búsqueda de productos por código principal, EAN alternativo o descripción con paginación en PostgreSQL, y buscador avanzado de Ventas por `#ticket`, cliente, fechas, estado y medio de pago.
- **Atajos de teclado para caja rápida** (`F2`, `F3`, `F6`, `F8`, `Esc`) y botones de acceso rápido para ítems sin código (pan, fiambre, bolsas, verduras, etc.).
- **Cobro simple y combinado (pago mixto)** en Efectivo, Débito, Crédito, QR y Cuenta Corriente, con cálculo exacto de vuelto y registro de efectivo neto en `pagos` para arqueo exacto.
- **Protección contra cortes de red e idempotencia estricta**: huella SHA-256 del carrito (`idempotency_hash`), bloqueo del POS mientras haya cobro pendiente de confirmación y verificación contra el servidor antes de liberar manualmente.
- **Promociones por medio de pago / tarjeta** (descuento porcentual y días vigentes) y ofertas por cantidad / bultos.
- **Tickets suspendidos persistentes** (`pos-state.json`, sobreviven reinicios o cortes de energía).
- **Visita guiada interactiva v1.5 por rol** (`? Guía`): spotlight con pasos prácticos para `CAJERO`, `SUPERVISOR` y `ADMIN` en el primer ingreso (y modo capacitación de equipo para `ADMIN`).
- **Visor de Cliente (segunda pantalla)** en tiempo real.
- **Periféricos reales y comprobantes térmicos completos**:
  - Impresión térmica RAW ESC/POS nativa (**WinSpool** en Windows / **CUPS** en Linux) de **tickets de venta, arqueos/cierres de caja (Z/X), recibos de Cuenta Corriente y comprobantes de devolución/Nota de Crédito**, apertura de cajón de dinero y facturas A4 HTML/PDF.
  - Lectura directa de **balanzas seriales RS-232 / USB** con parser multiprotocolo.
  - **QR dinámico de Mercado Pago In-Store multicaja** con `External POS ID` configurable por caja/terminal y consulta de estado de cobro.

### Caja, Seguridad, Pagos Combinados y Antifraude
- **Propiedad estricta de caja por terminal y usuario** (índices únicos parciales + `FOR SHARE`), contador de billetes, **arqueo ciego configurable**, ingresos/retiros manuales y desglose por medio de pago.
- **Anulaciones y devoluciones consistentes**:
  - Anulación post-cierre que preserva intacto el arqueo ya cerrado y registra el egreso en la caja abierta actual.
  - Confirmación explícita al anular efectivo perteneciente a una caja abierta de otro cajero.
  - En ventas fiadas: las devoluciones reducen primero la deuda pendiente y las anulaciones de fiados ya abonados aplican la **política configurable** (`ELEGIBLE`, `SALDO_A_FAVOR`, `DEVOLVER_EFECTIVO` o `SOLO_DEVOLUCIONES`), con soporte para saldo a favor.
  - En pagos combinados: tope de reintegro en efectivo según lo efectivamente cobrado en efectivo/fiado abonado, **referencia de reversa electrónica obligatoria** para reintegros por tarjeta/QR y **gestión de contracargos pendientes** (pestaña *Contracargos* en Ventas).
- **Roles diferenciados** (`ADMIN`, `SUPERVISOR`, `CAJERO`) con **PIN personal único por supervisor/admin** (token efímero firmado) para autorizar descuentos >10% o vaciado de carrito con trazabilidad completa.
- **Auditoría Antifraude inmutable con exportación CSV**: 9+ categorías auditadas (`ANULAR_VENTA`, `DEVOLUCION_VENTA`, `DESCUENTO_ALTO_VENTA`, `DIFERENCIA_ARQUEO_CAJA`, `EGRESO_CAJA_MANUAL`, `BAJA_PRECIO_PRODUCTO`, `BAJA_PRODUCTO`, `AJUSTE_STOCK_NEGATIVO`, `AJUSTE_CREDITO_CLIENTE`, `VACIAR_CARRITO`, intentos fallidos de PIN/login), con chips clickeables en el Dashboard y ventana dedicada **Auditoría y Antifraude** exportable a CSV.
- **Contraseñas seguras** (BCrypt, >= 8 caracteres con letras y números, cambio obligatorio en primer ingreso, bloqueo tras 5 intentos y rate limiting `auth-strict`), JWT estricto y secretos protegidos con **ASP.NET Core Data Protection**.

### Stock, Compras, Proveedores y Facturación ARCA / AFIP
- **Trazabilidad de lotes con descuento FEFO** (*First Expired, First Out*), alertas de vencimiento próximo y reposición automática ante anulaciones o devoluciones.
- **Inventario físico / recuento de góndola**, compras y cuenta corriente de proveedores (con **alerta automática de venta a pérdida** y actualización de precio de venta en el acto), **etiquetas de góndola filtradas por precios modificados hoy** en 1 clic y clientes en cuenta corriente con límite de crédito.
- **Facturación Electrónica ARCA / AFIP (WSAA + WSFEv1)**:
  - Factura y Nota de Crédito **A / B / C** con cálculo exacto por **alícuotas reales de IVA** (21%, 10,5%, 27%, 5%, 2,5% y exento), aplicación proporcional de descuentos generales, tope sin DNI para Consumidor Final y recuperación automática ante cortes vía `FECompConsultar`.
  - **Cola de contingencia automática** (reintento cada 5 min) para **Facturas y Notas de Crédito** (totales y parciales), bloqueo de facturación sobre ventas anuladas, transición automática a `ANULADA_NC` al completar el 100% en devoluciones parciales y botón de reintento puntual por devolución.
  - **Selector nativo de `.pfx` (`Examinar...`) y prueba de conexión ARCA en 1 clic**: verifica contraseña, clave privada, días hasta el vencimiento, WSAA y `FECompUltimoAutorizado`, con alertas tempranas visibles en el Dashboard.
  - Modo `SIMULADO` inconfundible (`DOCUMENTO NO VÁLIDO COMO FACTURA`).
- **Reportes y Libro IVA**: Resumen diario neto por medio de pago, rentabilidad por producto/categoría descontando devoluciones y descuentos, gastos operativos, resultado neto y exportación CSV de **Libro IVA Ventas** (incluyendo filas negativas `NOTA_CREDITO`) y **Libro IVA Compras**.
- **Puesta en Producción asistida**: pestaña **Puesta en Producción** en Configuración con **semáforo en vivo evaluado por el servidor** (7 controles de seguridad, ARCA/`.pfx`, backups `.sha256`, carpeta externa, catálogo y esquema BD) y botones *Ir a resolver →*.
- **Backups automáticos y verificables** (`pg_dump` + `.sha256`), copia a carpeta externa/pendrive/NAS y scripts de respaldo/restauración (`backup-server.ps1` / `restore-server.ps1`).

---

## Arquitectura

La solución sigue una arquitectura limpia en capas con acceso a datos puro en **Npgsql** y migraciones SQL embebidas e idempotentes (`001` a `031`):

```mermaid
flowchart LR
    UI["SupermercadoERP.Desktop<br/>(Avalonia UI 12 + MVVM)"] -->|HTTPS TLS / IPC + JWT| API["SupermercadoERP.Api<br/>(ASP.NET Core .NET 11)"]
    API --> APP["SupermercadoERP.Application<br/>(Contratos, DTOs y Políticas)"]
    API --> INFRA["SupermercadoERP.Infrastructure<br/>(Repositorios Npgsql)"]
    INFRA --> DOM["SupermercadoERP.Domain<br/>(Entidades)"]
    INFRA --> DB[("PostgreSQL<br/>(Solo localhost)")]
    API --> ARCA["ARCA / AFIP<br/>(WSAA + WSFEv1)"]
    API --> MP["Mercado Pago<br/>(QR In-Store)"]
    UI --> HW["Periféricos<br/>(ESC/POS · Balanza · Visor)"]
```

### Estructura del repositorio

| Proyecto / Carpeta | Responsabilidad |
| --- | --- |
| `SupermercadoERP.Domain` | Entidades de dominio del negocio. |
| `SupermercadoERP.Application` | Interfaces de repositorios, DTOs y políticas (`PasswordPolicy`, `PoliticasAnulacionFiado`, `FefoAllocator`). |
| `SupermercadoERP.Infrastructure` | Implementación de repositorios en PostgreSQL con `Npgsql`. |
| `SupermercadoERP.Api` | Web API REST (`/api/v1`), servicios Windows nativos, migraciones SQL embebidas (`001`–`029`), sync offline, ARCA/AFIP, contingencia, Mercado Pago, auditoría y backups. |
| `SupermercadoERP.Desktop` | Aplicación de escritorio multiplataforma en **Avalonia UI 12** + **CommunityToolkit.Mvvm**, Back-Office Ejecutivo ADMIN, Modo Offline SQLite, visita guiada interactiva v1.3, impresión ESC/POS, balanza serial y visor de cliente. |
| `SupermercadoERP.Tests` | Suite de **133 tests xUnit** (unitarios + integración real contra PostgreSQL efímero y SQLite local, prueba de carga de 10 cajas HTTPS simultáneas y catálogo masivo de 10.000 productos). |
| `installer/` | Instalador unificado Windows (**Inno Setup** `SafiePOS.iss` para roles Servidor y Caja), scripts PowerShell 5.1 (`setup-server.ps1`, `backup-server.ps1`, `restore-server.ps1`, `build-windows-installer.ps1`), esquema SQL y datos demo. |
| `docs/` | Guías operativas: [instalación multicaja](docs/guia-instalacion-multicaja.md), [checklist de puesta en producción](docs/checklist-puesta-en-produccion.md), [diseño de modo offline](docs/diseno-modo-offline.md) y [bitácora de visita guiada](docs/visita-guiada-cambios.txt). |

---

## Atajos de teclado en Caja (POS)

| Tecla | Acción |
| --- | --- |
| `F2` | Enfocar lector / buscador de productos |
| `F3` | Consulta rápida de precio (sin agregar al carrito) |
| `F6` | Suspender ticket actual |
| `F8` | Cobrar / finalizar venta |
| `Esc` | Cerrar modal activo, salir de la guía o limpiar diálogo |

---

## Requisitos previos

- **.NET 11 SDK**
- **PostgreSQL 15+** en ejecución (en Windows, el instalador embebe su propia instancia aislada en `127.0.0.1:5433`)
- *(Opcional)* `pg_dump` / `psql` en el `PATH` para respaldos automáticos en Linux
- *(Opcional en Linux)* `lp` (CUPS) para impresión térmica RAW por cola del sistema

---

## Instalación y ejecución local

### 1. Clonar el repositorio

```bash
git clone https://github.com/matiicarabajal-design/SupermercadoERP.git
cd SupermercadoERP
```

### 2. Configurar conexión a PostgreSQL

Creá o configurá `SupermercadoERP.Api/appsettings.Development.json` (ignorado por Git) o las variables de entorno correspondientes con `DefaultConnection` y una clave `Jwt:Key` segura (>= 32 caracteres).

Al iniciar la API, el migrador embebido (`DatabaseMigrator`) aplica automáticamente todas las migraciones SQL pendientes (`001`..`029`). En el primer arranque sin usuarios, el cliente abrirá **Configuración Inicial** para crear el administrador.

### 3. Compilar y ejecutar la suite completa (PostgreSQL real)

```bash
dotnet restore SupermercadoERP.sln
dotnet build SupermercadoERP.sln
dotnet test SupermercadoERP.sln
```

### 4. Ejecutar en modo desarrollo

```bash
# Terminal 1 - API
dotnet run --project SupermercadoERP.Api

# Terminal 2 - Aplicación de Escritorio
dotnet run --project SupermercadoERP.Desktop
```

### 5. Publicación y empaquetado para producción

- **Linux (self-contained):**
  ```bash
  ./scripts/publish-linux.sh
  ```
  Genera binarios independientes en `publish/linux-x64/api` y `publish/linux-x64/desktop`.

- **Windows (Instalador unificado Servidor + Cajas con Inno Setup):**
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\installer\build-windows-installer.ps1
  ```
  Publica `win-x64` (`api` y `desktop`) y compila [installer/SafiePOS.iss](installer/SafiePOS.iss) generando `installer\output\SafiePOS-Setup-*.exe`.

- **Puesta en marcha en un comercio real:** seguí la guía paso a paso en [docs/checklist-puesta-en-produccion.md](docs/checklist-puesta-en-produccion.md) y usá la pestaña **Configuración → Puesta en Producción** dentro del sistema.

---

## Stack tecnológico

- **Backend:** C# / .NET 11, ASP.NET Core Web API, JWT Bearer, BCrypt.Net, ASP.NET Core Data Protection, Kestrel HTTPS (TLS 1.2/1.3) + Servicios Windows nativos
- **Base de datos:** PostgreSQL, Npgsql, migraciones SQL embebidas e idempotentes (`001`–`029`) + SQLite local en caja para Modo Offline
- **Frontend Desktop:** Avalonia UI 12, CommunityToolkit.Mvvm, tema Claro/Oscuro 24/7 (`Slate & Teal Precision`), Back-Office ADMIN, Modo Offline, visita guiada interactiva v1.3
- **Testing:** xUnit (133 tests unitarios y de integración real contra PostgreSQL efímero y SQLite, concurrencia multicaja HTTPS y catálogo masivo de 10.000 productos)
- **Integraciones:** ARCA/AFIP (WSAA/WSFEv1), Mercado Pago In-Store QR, OpenFoodFacts, ESC/POS RAW (WinSpool / CUPS), Balanzas RS-232/USB
