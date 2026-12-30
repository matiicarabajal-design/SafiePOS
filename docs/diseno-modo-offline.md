# Diseño de Modo Offline (Venta sin conexión en Cajas) — SafiePOS

> **Estado:** Propuesta arquitectónica únicamente. **No implementado todavía.**

## 1. Objetivo y alcance
Permitir que las ~10 cajas de un supermercado continúen cobrando ventas básicas durante cortes temporales de red local o caídas breves del Servidor central, sin perder tickets ni generar ventas duplicadas al volver la conectividad.

**Qué SÍ permitir en modo offline:**
- Escaneo de productos por código de barras / PLU / código de balanza usando un catálogo cacheado localmente.
- Cálculo de precios (incluyendo listas y promociones vigentes cacheadas) y descuentos dentro del tope de cajero.
- Cobros en **Efectivo**, **Débito/Crédito** (cuando el posnet físico tiene conectividad propia o confirmación manual) y **Transferencia**.
- Impresión inmediata de **comprobante interno / ticket provisorio** (nunca factura ARCA con CAE hasta sincronizar).

**Qué NO permitir en modo offline (por riesgo financiero o legal):**
- Emisión de CAE ARCA en tiempo real (queda automáticamente en cola fiscal diferida).
- Cobros en **Cuenta Corriente (fiado)** sin saldo verificado (o solo bajo un límite de emergencia configurable por cliente y tope diario estricto, por defecto bloqueado).
- Apertura/cierre definitivo de caja (el cierre y arqueo final requieren sincronizar antes toda la cola local de la terminal).
- Edición de catálogo, compras a proveedores, devoluciones sobre ventas previas y gestión de usuarios.

---

## 2. Almacenamiento local por Caja (SQLite)
Cada PC Caja mantendrá una base liviana SQLite cifrada/protegida en `%LOCALAPPDATA%\SupermercadoERP\offline-cache.db` (separada de PostgreSQL, solo para resiliencia de esa terminal):

1. `catalogo_cache`: `producto_id`, `codigo_barras`, `codigos_alternativos`, `descripcion`, `precio_venta`, `costo_unitario`, `iva_porcentaje`, `activo`, `row_version`, `actualizado_en`.
2. `promociones_cache` y `listas_precios_cache`: snapshot de reglas vigentes.
3. `sesion_offline_cache`: `usuario_id`, `username`, `rol`, `pin_hash` / token de sesión actual, `caja_id_abierta`, `sucursal_id`, `numero_caja`, `expira_en` (máx. 12 horas sin revalidar contra el servidor).
4. `cola_ventas_offline`:
   - `idempotency_key` (UUID PK — mismo contrato que `ventas.idempotency_key` en PostgreSQL)
   - `payload_json` (snapshot completo de `RegistrarVentaDto` + timestamp local + `secuencia_local`)
   - `estado` (`PENDIENTE`, `SINCRONIZANDO`, `SINCRONIZADA`, `CONFLICTO`)
   - `venta_id_remota` (BIGINT nullable)
   - `intentos`, `ultimo_error`, `creado_en`, `sincronizado_en`

---

## 3. Sincronización de catálogo (Servidor → Cajas)
- Endpoint delta en API: `GET /api/v1/sync/catalogo?desde=<timestamp_o_version>` que devuelva solo productos/precios modificados desde la última marca.
- Cada caja sincroniza:
  - Al iniciar sesión (snapshot completo si caché vacía, delta si ya existe).
  - En segundo plano cada 5 minutos mientras esté en línea.
- **Antigüedad máxima del caché:** si el caché supera un umbral configurable (ej. 24 horas sin sincronizar), mostrar advertencia visible de precios potencialmente desactualizados.

---

## 4. Flujo de cobro y sincronización (Caja → Servidor)
1. **Detección de corte:** al caer `/api/v1/health` (o timeout al cobrar), el cajero ve banner amarillo/rojo **"MODO OFFLINE ACTIVO — Ventas en cola local (N pendientes)"**.
2. **Registro local atómico:**
   - La venta se guarda en `cola_ventas_offline` dentro de una transacción SQLite con su `idempotency_key` único y `caja_id` del turno ya abierto antes del corte.
   - Se imprime ticket claramente rotulado **`COMPROBANTE PROVISORIO (MODO OFFLINE)`** con el código local y sin CAE.
3. **Reconexión y envío ordenado (FIFO):**
   - Un worker en background en la Caja detecta la vuelta de `/api/v1/health`.
   - Toma las ventas `PENDIENTE` en orden cronológico y las envía a `POST /api/v1/ventas` (o un endpoint batch `POST /api/v1/ventas/sincronizar-offline`) conservando su `idempotency_key`.
   - Como el servidor ya tiene índice único `uq_ventas_idempotency_key`, cualquier reintento por micro-corte es 100% idempotente (nunca duplica ventas ni descuenta stock dos veces).
4. **Cierre de caja bloqueado si hay cola pendiente:**
   - `CerrarCaja` en Desktop y API valida que no existan ventas offline pendientes de sincronizar en la terminal; solo después de vaciar la cola se calcula el arqueo final exacto.

---

## 5. Resolución de conflictos y reglas de consistencia
| Conflicto posible al sincronizar | Estrategia recomendada |
|---|---|
| **Stock llegó a 0 por otra caja** | Las ventas offline ya fueron entregadas físicamente al cliente; el servidor debe aceptarlas permitiendo stock negativo y registrando auditoría `VENTA_OFFLINE_STOCK_NEGATIVO` para conteo físico posterior. |
| **Cambio de precio durante el corte** | Respetar el precio efectivamente cobrado al cliente en el ticket offline (enviando flag `origen_offline = true` con precio capturado y auditoría de diferencia de precio si cambió en catálogo). |
| **Producto desactivado durante el corte** | Permitir sincronizar la venta histórica con alerta de auditoría, en lugar de dejarla trabada indefinidamente. |
| **La caja fue cerrada por un ADMIN mientras la terminal estaba offline** | Pasar el registro local a estado `CONFLICTO` visible en un panel de **"Conciliación Offline"** para que un ADMIN/SUPERVISOR la reasigne a una caja abierta o la registre con auditoría. |
| **Facturación ARCA** | Una vez sincronizada la venta en PostgreSQL, si la operación requiere factura electrónica, encolarla automáticamente en `cola_contingencia_fiscal` (respetando el plazo legal de fecha de comprobante ARCA). |

---

## 6. Seguridad en modo offline
- Nunca almacenar contraseñas en texto plano en la Caja; solo permitir operar offline si el cajero **ya había iniciado sesión y abierto su caja** antes del corte, con un límite máximo de tiempo offline (ej. 8–12 horas).
- Autorizaciones de supervisor offline (descuentos > 10%, borrado de ítems): restringir o requerir reconexión; por defecto deshabilitar descuentos por encima del tope de cajero durante cortes.
- Registrar en `auditoria_eventos` del servidor el evento `SINCRONIZACION_OFFLINE` con timestamp local de caja, timestamp de servidor y terminal de origen.

---

## 7. Esfuerzo estimado y prerequisitos
- **Prerequisitos ya cubiertos en Fases 1–3:** `idempotency_key` único en PostgreSQL, `row_version` en productos, `cola_contingencia_fiscal` ARCA, y monitor de estado de red en Desktop.
- **Trabajo futuro cuando se decida implementar:** agregar `Microsoft.Data.Sqlite` a Desktop, endpoint delta de catálogo, endpoint de sincronización offline con política de precios/stock capturados, UI de cola pendiente y tests de partición de red simulada.
