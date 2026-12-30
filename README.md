<div align="center">
  <img src="SupermercadoERP.Desktop/Assets/safiepos-logo.png" alt="SafiePOS Logo" width="128" />

  <h1>SafiePOS · SupermercadoERP</h1>

  <p>
    <strong>Sistema integral de Punto de Venta (POS) y ERP para supermercados, autoservicios y comercios minoristas de Argentina.</strong>
  </p>

  <p>
    <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Avalonia%20UI-12.1-8B44AC?style=flat-square" alt="Avalonia UI 12" />
    <img src="https://img.shields.io/badge/PostgreSQL-Npgsql-4169E1?style=flat-square&logo=postgresql&logoColor=white" alt="PostgreSQL" />
    <img src="https://img.shields.io/badge/ARCA%20%2F%20AFIP-WSFEv1-059669?style=flat-square" alt="ARCA AFIP" />
    <img src="https://img.shields.io/badge/Tests-58%20passing-10B981?style=flat-square" alt="Tests" />
    <img src="https://img.shields.io/badge/Platform-Linux%20%7C%20Windows-334155?style=flat-square" alt="Linux & Windows" />
  </p>
</div>

---

## Descripción general

**SafiePOS (SupermercadoERP)** es una aplicación de escritorio multiplataforma (Linux y Windows) con backend local embebido sobre **ASP.NET Core + PostgreSQL**, pensada para operar en caja las 24 horas con respuesta instantánea, control de stock real, trazabilidad antifraude y facturación electrónica argentina (**ARCA / AFIP**).

El sistema corre de forma autónoma (el cliente de escritorio levanta automáticamente la API local por IPC/Unix Socket o HTTP) y cuenta con una interfaz moderna en modo **Claro** y **Oscuro** diseñada para uso prolongado en mostrador.

---

## Capturas de pantalla

### Punto de Venta (POS) — Modo Oscuro y Modo Claro 24/7
Operación rápida en caja con lector de código de barras, productos pesables, accesos rápidos sin código, billetes rápidos, cálculo de vuelto, QR dinámico de Mercado Pago y botones de balanza / espera (`F6`) / cobro (`F8`).

| Modo Oscuro (Cobro en Efectivo y Vuelto) | Modo Claro (Cobro con QR Mercado Pago) |
| :---: | :---: |
| ![POS Modo Oscuro](docs/screenshots/02-pos-oscuro.png) | ![POS Modo Claro](docs/screenshots/03-pos-claro.png) |

### Dashboard Ejecutivo y Gestión de Productos
Panel gerencial en tiempo real con ventas del día, ticket promedio, stock bajo, lotes próximos a vencer, distribución por medio de pago y auditoría antifraude, junto a modales unificados para catálogo, precios, promociones, vencimientos y códigos alternativos.

| Dashboard Ejecutivo (Admin) | Gestión de Productos, Precios y Lotes |
| :---: | :---: |
| ![Dashboard Ejecutivo](docs/screenshots/04-dashboard.png) | ![Gestión de Productos](docs/screenshots/05-gestion.png) |

### Acceso por Turno y Visor de Cliente (Segunda Pantalla)
Ingreso seguro por rol (`ADMIN`, `SUPERVISOR`, `CAJERO`) con selector directo de tema, y segunda pantalla orientada al cliente mostrando cada artículo escaneado, ahorros aplicados y el total en vivo.

| Inicio de Sesión | Visor de Cliente (2da Pantalla) |
| :---: | :---: |
| ![Login SafiePOS](docs/screenshots/01-login.png) | ![Visor de Cliente](docs/screenshots/06-visor-cliente.png) |

---

## Funcionalidades principales

### Punto de Venta (POS)
- **Escaneo rápido y búsqueda instantánea** con soporte para múltiples códigos alternativos (EAN) por producto, códigos pesables de balanza (`20`/`21`) y bultos/packs.
- **Atajos de teclado para caja rápida** (`F2`, `F3`, `F6`, `F8`, `Esc`) y botones de acceso rápido para ítems sin código (pan, fiambre, bolsas, verduras, etc.).
- **Cobro simple y combinado (pago mixto)** en Efectivo, Débito, Crédito, QR y Cuenta Corriente, con cálculo automático de vuelto y billetes rápidos.
- **Promociones por medio de pago / tarjeta** (descuento porcentual y días vigentes) y ofertas por cantidad / bultos.
- **Tickets suspendidos persistentes** (sobreviven reinicios o cortes de energía) y recuperación automática del carrito.
- **Visor de Cliente (segunda pantalla)** en tiempo real mostrando último artículo escaneado, detalle, ahorro y total.
- **Periféricos reales**:
  - Impresión térmica RAW ESC/POS nativa (**WinSpool** en Windows / **CUPS** en Linux), apertura de cajón de dinero y exportación de facturas A4 HTML/PDF.
  - Lectura directa de **balanzas seriales RS-232 / USB** con parser multiprotocolo.
  - **QR dinámico de Mercado Pago In-Store** con consulta de estado de cobro.

### Caja, Seguridad y Antifraude
- **Apertura y cierre de turno** con contador de billetes, **arqueo ciego configurable**, ingresos/retiros de caja y desglose por medio de pago.
- **Roles diferenciados** (`ADMIN`, `SUPERVISOR`, `CAJERO`) con autorización mediante **PIN de supervisor firmado con token efímero** para descuentos manuales, anulaciones, quita de ítems y apertura manual de cajón.
- **Auditoría antifraude** en tiempo real visible desde el Dashboard Ejecutivo.
- **Contraseñas hasheadas con BCrypt**, JWT con expiración controlada y secretos sensibles (certificados `.pfx`, tokens de Mercado Pago) protegidos con **ASP.NET Core Data Protection**.

### Stock, Compras, Proveedores y Facturación
- **Trazabilidad de lotes con descuento FEFO** (*First Expired, First Out*), alertas de vencimiento próximo y restauración automática ante anulaciones o devoluciones.
- **Inventario físico / recuento de góndola** con cálculo de diferencias y ajuste masivo auditado.
- **Stock negativo configurable** desde parámetros operativos del comercio.
- **Compras y cuenta corriente de proveedores** con registro de facturas, vencimientos, pagos parciales y consulta de saldos.
- **Clientes y cuenta corriente (fiado)** con límite de crédito, historial de movimientos y cobranzas.
- **Facturación Electrónica ARCA / AFIP (WSAA + WSFEv1)** con Factura A/B/C, validación de tope de DNI para Consumidor Final, emisión de **Notas de Crédito por devoluciones parciales** y reimpresión de comprobantes.
- **Dashboard Ejecutivo y Reportes**: ventas diarias, gráfico por medio de pago, reposición por stock bajo, gastos operativos y **reporte de rentabilidad neta** (margen bruto menos gastos), exportables a CSV.
- **Respaldos automáticos** (`pg_dump`) con retención configurable y espejo en carpeta externa / pendrive.

---

## Arquitectura

La solución sigue una arquitectura limpia en capas con acceso a datos puro en **Npgsql** y migraciones SQL embebidas y versionadas (`001` a `019`):

```mermaid
flowchart LR
    UI["SupermercadoERP.Desktop<br/>(Avalonia UI 12 + MVVM)"] -->|IPC / REST JWT| API["SupermercadoERP.Api<br/>(ASP.NET Core .NET 11)"]
    API --> APP["SupermercadoERP.Application<br/>(Contratos y DTOs)"]
    API --> INFRA["SupermercadoERP.Infrastructure<br/>(Repositorios Npgsql)"]
    INFRA --> DOM["SupermercadoERP.Domain<br/>(Entidades)"]
    INFRA --> DB[("PostgreSQL")]
    API --> ARCA["ARCA / AFIP<br/>(WSAA + WSFEv1)"]
    API --> MP["Mercado Pago<br/>(QR In-Store)"]
    UI --> HW["Periféricos<br/>(ESC/POS · Balanza · Visor)"]
```

### Estructura del repositorio

| Proyecto / Carpeta | Responsabilidad |
| --- | --- |
| `SupermercadoERP.Domain` | Entidades de dominio del negocio. |
| `SupermercadoERP.Application` | Interfaces de repositorios y DTOs desacoplados. |
| `SupermercadoERP.Infrastructure` | Implementación de repositorios en PostgreSQL con `Npgsql`. |
| `SupermercadoERP.Api` | Web API REST (`/api/v1`), autenticación JWT, migraciones SQL embebidas, ARCA/AFIP, Mercado Pago y backups. |
| `SupermercadoERP.Desktop` | Aplicación de escritorio multiplataforma en **Avalonia UI 12** + **CommunityToolkit.Mvvm**, impresión ESC/POS, balanza serial y visor de cliente. |
| `SupermercadoERP.Tests` | Suite de pruebas unitarias e integración lógica en **xUnit** (58 tests). |
| `installer/` | Script de instalador Windows (**Inno Setup** `SafiePOS.iss`), esquema SQL y datos demo. |
| `scripts/` | Scripts de publicación para Linux (`publish-linux.sh`), backups y generación de instalador. |

---

## Atajos de teclado en Caja (POS)

| Tecla | Acción |
| --- | --- |
| `F2` | Enfocar lector / buscador de productos |
| `F3` | Consulta rápida de precio (sin agregar al carrito) |
| `F6` | Suspender ticket actual |
| `F8` | Cobrar / finalizar venta |
| `Esc` | Cerrar modal activo o limpiar diálogo |

---

## Requisitos previos

- **.NET 11 SDK**
- **PostgreSQL 15+** en ejecución
- *(Opcional)* `pg_dump` en el `PATH` para respaldos automáticos
- *(Opcional en Linux)* `lp` (CUPS) para impresión térmica RAW por cola del sistema

---

## Instalación y ejecución local

### 1. Clonar el repositorio

```bash
git clone https://github.com/matiicarabajal-design/SupermercadoERP.git
cd SupermercadoERP
```

### 2. Configurar conexión a PostgreSQL

Creá o configurá `SupermercadoERP.Api/appsettings.Development.json` (ignorado por Git) o las variables de entorno correspondientes con tu cadena de conexión `DefaultConnection` y una clave `Jwt:Key`.

Al iniciar la API, el migrador embebido (`DatabaseMigrator`) aplica automáticamente todas las migraciones SQL pendientes en orden. En el primer arranque sin usuarios, el cliente abrirá la pantalla de **Configuración Inicial** para crear el administrador.

### 3. Compilar y ejecutar pruebas

```bash
dotnet restore SupermercadoERP.sln
dotnet build SupermercadoERP.sln
dotnet test SupermercadoERP.Tests/SupermercadoERP.Tests.csproj
```

### 4. Ejecutar en modo desarrollo

```bash
# Terminal 1 - API
dotnet run --project SupermercadoERP.Api

# Terminal 2 - Aplicación de Escritorio
dotnet run --project SupermercadoERP.Desktop
```

### 5. Publicar binarios self-contained (Linux)

```bash
./scripts/publish-linux.sh
```

Genera binarios independientes en `publish/linux-x64/api` y `publish/linux-x64/desktop`. Al abrir `SupermercadoERP.Desktop`, levanta automáticamente el servidor local embebido.

Para generar el instalador de Windows con PostgreSQL embebido, revisá [installer/SafiePOS.iss](installer/SafiePOS.iss) y [scripts/build-installer.sh](scripts/build-installer.sh).

---

## Stack tecnológico

- **Backend:** C# / .NET 11, ASP.NET Core Web API, JWT Bearer, BCrypt.Net, ASP.NET Core Data Protection
- **Base de datos:** PostgreSQL, Npgsql, migraciones SQL embebidas
- **Frontend Desktop:** Avalonia UI 12, CommunityToolkit.Mvvm, tema adaptativo Claro/Oscuro 24/7
- **Testing:** xUnit (`PosCalculationService`, `AfipService`, `BalanzaParser`, reglas de seguridad, operación de piso, bloques 2 y 3)
- **Integraciones:** ARCA/AFIP (WSAA/WSFEv1), Mercado Pago In-Store QR, OpenFoodFacts, ESC/POS RAW (WinSpool / CUPS), Balanzas RS-232/USB
