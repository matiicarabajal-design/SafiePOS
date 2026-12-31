<div align="center">
  <img src="SupermercadoERP.Desktop/Assets/safiepos-logo.png" alt="SafiePOS Logo" width="120" />

  <h1>SafiePOS · Sistema de Punto de Venta y Gestión para Supermercados</h1>

  <p>
    <strong>Solución integral de caja rápida, control de stock, facturación electrónica argentina (ARCA / AFIP) y supervisión multicaja en tiempo real para supermercados, autoservicios y comercios minoristas.</strong>
  </p>

  <p>
    <img src="https://img.shields.io/badge/Versión-1.2.0-0D9488?style=flat-square" alt="Versión 1.2.0" />
    <img src="https://img.shields.io/badge/ARCA%20%2F%20AFIP-Factura%20Electrónica-059669?style=flat-square" alt="ARCA AFIP" />
    <img src="https://img.shields.io/badge/Modo%20Offline-Caja%20Continua-0284C7?style=flat-square" alt="Modo Offline" />
    <img src="https://img.shields.io/badge/Tests-138%20passing-10B981?style=flat-square" alt="Tests" />
    <img src="https://img.shields.io/badge/Plataforma-Windows%20%7C%20Linux-334155?style=flat-square" alt="Windows y Linux" />
  </p>
</div>

---

## ¿Qué es SafiePOS?

**SafiePOS** es un sistema de escritorio pensado para operar **una o múltiples cajas simultáneas las 24 horas** con la agilidad que exige un mostrador real y el control que necesita un dueño o encargado.

Funciona tanto en una **sola computadora** como en una **red local con varias cajas conectadas a un servidor central**. Cuenta con diseño corporativo claro y oscuro adaptado para jornadas largas, moneda y formatos argentinos (`es-AR`), facturación electrónica oficial y capacitación interactiva integrada para el personal.

---

## Recorrido visual del sistema

### 1. Punto de Venta (POS) — Modo Oscuro y Modo Claro 24/7
Pantalla de caja despejada para cobrar en segundos: escaneo continuo de código de barras, productos pesables, detección automática de combos y ofertas, cálculo de vuelto integrado, pagos simples o combinados y accesos rápidos personalizables.

| Modo Oscuro · Cobro en Efectivo, Combo aplicado y Vuelto | Modo Claro · Cobro con Tarjeta / QR |
| :---: | :---: |
| ![POS Modo Oscuro](docs/screenshots/02-pos-oscuro.png) | ![POS Modo Claro](docs/screenshots/03-pos-claro.png) |

### 2. Back-Office Ejecutivo (`ADMIN`) y Panel Operativo (`SUPERVISOR`)
Cada rol entra a la pantalla que realmente necesita. Ambos incluyen el **Monitor de Cajas en Vivo** (cajas activas, libres, paradas, sin señal, cerradas y alertas de retiro de efectivo). El `ADMIN` ve métricas gerenciales, salud operativa y antifraude; el `SUPERVISOR` ve solo la operación de piso y puede abrir el POS en 1 clic para cubrir horas pico.

| Dashboard Ejecutivo (`ADMIN`) + Monitor de Cajas en Vivo | Panel Operativo de Turno (`SUPERVISOR`) |
| :---: | :---: |
| ![Dashboard Ejecutivo Admin](docs/screenshots/04-dashboard.png) | ![Panel Operativo Supervisor](docs/screenshots/07-supervisor-monitor.png) |

### 3. Gestión de Productos, Precios, Combos y Promociones
Módulos ordenados y simples de navegar: catálogo paginado de miles de artículos, recepción rápida de mercadería, aumentos masivos con etiquetas de góndola de precios modificados hoy, y combos cruzados (*3×2*, *Combo precio fijo*, *2da unidad al X%*).

| Catálogo, Precios y Etiquetas (5 secciones) | Promociones, Combos y Mix & Match |
| :---: | :---: |
| ![Gestión de Productos y Precios](docs/screenshots/05-gestion.png) | ![Combos y Promociones](docs/screenshots/08-combos-promos.png) |

### 4. Acceso Seguro y Visor de Cliente (Segunda Pantalla)
Ingreso protegido por rol con cambio obligatorio de clave en el primer acceso, y segunda pantalla orientada al comprador mostrando cada producto escaneado, ahorros aplicados y total en vivo.

| Inicio de Sesión por Terminal | Visor de Cliente (2da Pantalla) |
| :---: | :---: |
| ![Inicio de Sesión](docs/screenshots/01-login.png) | ![Visor de Cliente](docs/screenshots/06-visor-cliente.png) |

---

## Requerimientos Funcionales (Todo lo que hace el sistema)

### 1. Punto de Venta y Cobro Rápido
- **Escaneo ágil con teclado y lector**: lectura de códigos EAN-13, EAN-8, códigos alternativos, packs/bultos y etiquetas pesables de balanza, más búsqueda instantánea por nombre.
- **Atajos de mostrador**: `F2` buscar, `F3` consultar precio sin cargar al carrito, `F6` poner cliente en espera (sobrevive reinicios), `F8` cobrar y emitir ticket, `Esc` cerrar/limpiar.
- **Accesos rápidos configurables**: botones sin código (Panadería, Verdulería, Bolsas, Hielo, etc.) personalizables por el administrador.
- **Medios de pago simples y combinados (`+ Mixto`)**: Efectivo (con billetes rápidos y cálculo exacto de vuelto), Débito, Crédito, QR / Transferencia (incluido **QR dinámico de Mercado Pago por caja**) y Cuenta Corriente.
- **Visor de cliente en segunda pantalla**: muestra al comprador el último artículo escaneado, el listado, los descuentos/combos ahorrados, el total y el vuelto.

### 2. Roles, Back-Office y Monitor de Cajas en Vivo
- **Tres perfiles claramente separados**:
  - **Cajero**: entra directo a vender, sin acceso a costos, reportes ni configuración.
  - **Supervisor**: entra a su **Panel Operativo de Turno** (cajas abiertas, faltantes, vencimientos y contracargos, sin ver ganancias ni datos sensibles de gerencia) con botón **`Abrir POS / Caja`** siempre a 1 clic.
  - **Administrador**: entra al **Back-Office Ejecutivo** (ventas, rentabilidad, alertas de salud operativa, auditoría, usuarios, ARCA y configuración), con switch **`Modo Cajero ON/OFF`** (apagado por defecto) si alguna vez necesita atender caja.
- **Monitor de Cajas en Vivo**: muestra en tiempo real todas las cajas del local clasificadas automáticamente en **`ACTIVA`**, **`LIBRE`**, **`PARADA`**, **`SIN CONEXIÓN`** o **`CERRADA`**, junto al operador de turno, ítems en carrito, cantidad de tickets, acceso en 1 clic al arqueo y **alerta de retiro de efectivo sugerido** cuando una caja supera el tope configurado en cajón.

### 3. Catálogo, Precios, Promociones y Etiquetas
- **Catálogo masivo y ordenado**: búsqueda rápida para más de 10.000 productos, múltiples códigos de barras alternativos por artículo, categorías, unidades y consulta de datos por código de barras.
- **Actualización masiva de precios y listas**: subas/bajas por porcentaje con redondeo (por categoría, proveedor, marca o todo el catálogo), vista previa antes de aplicar, historial con reversión, listas de precios diferenciadas (ej. Minorista / Mayorista) e importación/exportación CSV.
- **Etiquetas de góndola en 1 clic**: genera hojas A4 listas para imprimir con precio y código de barras EAN-13; incluye botón **`Precios mod. hoy`** para imprimir únicamente los artículos que cambiaron de precio en el día.
- **Promociones, Combos y Tarjetas**: descuentos bancarios por tarjeta/día, ofertas por cantidad y **Combos / Mix & Match** (*3×2 combinando productos*, *Combo precio fijo* como Fernet + Coca, *2da unidad al X%*) aplicados automáticamente al escanear.

### 4. Stock, Vencimientos, Compras y Proveedores
- **Control físico unificado**: movimientos de stock (ingresos, egresos y mermas), **trazabilidad por lotes con descuento FEFO** (descuenta primero lo que vence antes), alertas de vencimiento próximo, listado de **faltantes y reposición sugerida** e **inventario físico** (recuento de góndola).
- **Recepción rápida y Compras**: ingreso ágil de mercadería y facturas de proveedores con **cuenta corriente de proveedores**, vencimientos de facturas y pagos.
- **Alerta automática de venta a pérdida**: al cargar una compra con un costo nuevo igual o superior al precio de venta actual, el sistema avisa en pantalla, sugiere un precio actualizado y permite corregirlo en el acto (dejando la etiqueta lista para imprimir).

### 5. Clientes y Cuenta Corriente (Fiado)
- **Gestión de clientes y límites de crédito**: alta de clientes con DNI/CUIT, condición frente al IVA y tope de crédito configurable.
- **Cobros de deuda con imputación inteligente**: por defecto cobra en 1 clic cancelando primero las facturas más antiguas (FIFO), con opción para elegir comprobantes puntuales a cancelar y soporte de **saldo a favor**.
- **Comprobante térmico de cobro**: entrega recibo impreso de pago en cuenta corriente con saldo actualizado.

### 6. Caja, Arqueos, Anulaciones y Devoluciones
- **Control estricto de turnos**: cada caja queda vinculada a una terminal y un cajero, con contador de billetes, **arqueo ciego configurable** (oculta el efectivo esperado al cajero hasta el cierre), ingresos/retiros manuales y comprobante térmico de arqueo (Z/X).
- **Devoluciones parciales y anulaciones blindadas**:
  - Repone stock y lotes automáticamente, emite comprobante térmico de devolución/Nota de Crédito y calcula el reintegro respetando los medios de pago originales.
  - Si se anula una venta de una caja ya cerrada, no altera el arqueo histórico y registra el egreso en la caja abierta actual.
  - En ventas fiadas ya abonadas parcialmente, aplica la política elegida por el comercio (elegir al anular, saldo a favor, devolver efectivo o derivar a devoluciones).
  - En anulaciones o devoluciones de pagos electrónicos (tarjeta/QR), exige referencia de reversa y gestiona **contracargos pendientes** desde una pestaña dedicada.

### 7. Facturación Electrónica Argentina (ARCA / AFIP)
- **Facturas y Notas de Crédito A, B y C**: cálculo real discriminando alícuotas de IVA (21%, 10,5%, 27%, 5%, 2,5% y exento), descuentos proporcionales, código QR oficial y control del tope de Consumidor Final sin DNI/CUIT.
- **Cola de contingencia automática**: si los servidores de ARCA se caen al momento de cobrar o devolver, la venta no se detiene; el comprobante (Factura o Nota de Crédito) queda encolado y se reintenta automáticamente hasta obtener CAE.
- **Diagnóstico en 1 clic**: selector de certificado `.pfx` y botón de prueba que verifica contraseña, vencimiento en días y conexión real con ARCA antes de pasar de Homologación a Producción.
- **Modo pruebas inconfundible**: mientras no esté en Producción, los comprobantes se rotulan claramente como no válidos como factura.

### 8. Reportes, Rentabilidad y Control Contable
- **Resumen diario neto**: totales cobrados por medio de pago (efectivo, débito, crédito, QR, cuenta corriente), ya descontando anulaciones y devoluciones.
- **Rentabilidad y gastos**: margen por producto y categoría, registro de gastos operativos del local y resultado neto del período.
- **Exportación para contador**: descarga en CSV del **Libro IVA Ventas** (incluyendo Notas de Crédito) y **Libro IVA Compras**.

### 9. Periféricos, Impresión y Capacitación Integrada
- **Comprobantes completos**: tickets térmicos ESC/POS (58 mm u 80 mm) de venta, arqueo/cierre, recibo de cuenta corriente, devolución/NC y ticket provisorio offline; facturas A4 listas para PDF/impresión y apertura automática de cajón de dinero.
- **Hardware de mostrador**: impresoras térmicas (Windows y Linux), lectores de código de barras, balanzas seriales/USB y QR dinámico de Mercado Pago independiente por caja.
- **Visita guiada interactiva (`? Guía`)**: recorrido paso a paso en pantalla para `CAJERO`, `SUPERVISOR` y `ADMIN` en el primer ingreso (y modo capacitación de equipo para `ADMIN`).
- **Semáforo de Puesta en Producción**: tablero de 7 controles automáticos (claves, PINs, ARCA, backups, carpeta externa, catálogo y base de datos) con accesos directos para dejar el comercio listo.

---

## Requerimientos No Funcionales (Calidad, Seguridad y Confiabilidad)

| Área | Garantía del sistema |
| --- | --- |
| **Seguridad y Antifraude** | Contraseñas encriptadas con cambio obligatorio al primer ingreso, bloqueo ante intentos fallidos, **PIN personal único por supervisor** para autorizar descuentos altos o vaciado de carritos, y **bitácora antifraude inmutable** (anulaciones, devoluciones, bajas de precio, mermas, diferencias de arqueo, aperturas manuales de cajón, etc.) con filtro y exportación a CSV. |
| **Continuidad ante Cortes (Modo Offline)** | Si se corta la red local con una caja abierta, la caja sigue cobrando usando su catálogo local, emite comprobante provisorio sin CAE, impide cerrar el turno con ventas pendientes y sincroniza todo automáticamente en orden al volver la conexión, detectando y permitiendo conciliar cualquier conflicto. |
| **Integridad y Cero Cobros Duplicados** | Toda regla de negocio y seguridad se valida en el servidor (nunca solo en pantalla). Protección contra doble cobro ante microcortes de red: cada venta lleva una huella única verificada contra el servidor antes de permitir reintentos. |
| **Rendimiento Multicaja** | Diseñado y probado bajo carga simultánea de **10 cajas operando en paralelo** y catálogos de **10.000+ productos** con búsquedas paginadas en milisegundos y diferencias de arqueo `$0,00`. |
| **Respaldos y Recuperación** | Backups automáticos y manuales verificados con firma de integridad (`.sha256`), copia automática a pendrive/disco externo/NAS y scripts listos para restaurar el servidor completo en minutos. |
| **Usabilidad 24/7** | Interfaz clara y oscura con alto contraste, revelación progresiva (oculta controles que el comercio no usa) y formatos locales argentinos (`es-AR`). |
| **Instalación y Actualización Segura** | Instalador unificado para Windows (elige rol **Servidor** o **Caja**), comunicación cifrada en red local (HTTPS con verificación de certificado) y **actualizaciones *in-place* seguras** que respaldan, detienen servicios, actualizan la base de datos automáticamente y preservan los periféricos locales de cada caja. |
| **Calidad Verificada** | Respaldado por **138 pruebas automatizadas** ejecutadas contra bases de datos PostgreSQL y SQLite reales (concurrencia, arqueos, devoluciones, ARCA, combos, offline y monitor en vivo). |

---

## Puesta en marcha e información técnica resumida

- **Guías paso a paso incluidas**:
  - [Checklist de puesta en producción](docs/checklist-puesta-en-produccion.md) (instalación, ARCA, periféricos, backups y actualizaciones).
  - [Guía de instalación multicaja en Windows](docs/guia-instalacion-multicaja.md).
  - [Contexto técnico y estado del proyecto](docs/contexto-proyecto.txt).
- **Tecnologías**: `.NET 11` (ASP.NET Core API + Avalonia UI 12), `PostgreSQL` (migraciones automáticas `001`–`031`) + `SQLite` local para modo offline, `Inno Setup` para el instalador Windows y `xUnit` (138 tests).

### Ejecución rápida para desarrolladores

```bash
# Clonar y correr la suite completa (requiere .NET 11 SDK y PostgreSQL 15+)
git clone https://github.com/matiicarabajal-design/SafiePOS.git
cd SafiePOS
dotnet test SupermercadoERP.sln

# Levantar API y Desktop en desarrollo
dotnet run --project SupermercadoERP.Api
dotnet run --project SupermercadoERP.Desktop
```

- **Publicar en Linux:** `./scripts/publish-linux.sh`
- **Generar instalador Windows (`SafiePOS-Setup-1.2.0.exe`):** `powershell -ExecutionPolicy Bypass -File .\installer\build-windows-installer.ps1`
