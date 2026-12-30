-- ============================================================
-- 018: Bloque 2 - Toma de inventario físico, Cuenta Corriente
--      de Proveedores, Múltiples EAN por producto y Backup externo
-- ============================================================

-- 1. Toma de inventario físico (conteo cíclico por góndola)
CREATE TABLE IF NOT EXISTS public.inventarios_fisicos (
    id BIGSERIAL PRIMARY KEY,
    sucursal_id BIGINT NOT NULL DEFAULT 1,
    usuario_id BIGINT NOT NULL REFERENCES public.usuarios(id),
    estado VARCHAR(20) NOT NULL DEFAULT 'ABIERTO'
        CHECK (estado IN ('ABIERTO', 'APLICADO', 'CANCELADO')),
    observaciones TEXT,
    total_diferencia_valor NUMERIC(14,2) NOT NULL DEFAULT 0.00,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    aplicado_en TIMESTAMPTZ,
    aplicado_por BIGINT REFERENCES public.usuarios(id)
);

CREATE TABLE IF NOT EXISTS public.inventario_fisico_items (
    id BIGSERIAL PRIMARY KEY,
    inventario_id BIGINT NOT NULL REFERENCES public.inventarios_fisicos(id) ON DELETE CASCADE,
    producto_id BIGINT NOT NULL REFERENCES public.productos(id),
    stock_teorico NUMERIC(12,3) NOT NULL DEFAULT 0,
    stock_contado NUMERIC(12,3) NOT NULL DEFAULT 0,
    costo_unitario NUMERIC(14,2) NOT NULL DEFAULT 0,
    diferencia NUMERIC(12,3) GENERATED ALWAYS AS (stock_contado - stock_teorico) STORED,
    diferencia_valor NUMERIC(14,2) GENERATED ALWAYS AS (ROUND((stock_contado - stock_teorico) * costo_unitario, 2)) STORED,
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_inventario_producto UNIQUE (inventario_id, producto_id)
);

-- 2. Cuenta Corriente de Proveedores y vencimiento de facturas de compra
ALTER TABLE public.proveedores
    ADD COLUMN IF NOT EXISTS saldo_actual NUMERIC(14,2) NOT NULL DEFAULT 0.00;

ALTER TABLE public.compras
    ADD COLUMN IF NOT EXISTS fecha_vencimiento DATE,
    ADD COLUMN IF NOT EXISTS pagada BOOLEAN NOT NULL DEFAULT TRUE,
    ADD COLUMN IF NOT EXISTS monto_pagado NUMERIC(14,2) NOT NULL DEFAULT 0.00;

CREATE TABLE IF NOT EXISTS public.movimientos_proveedor (
    id BIGSERIAL PRIMARY KEY,
    proveedor_id BIGINT NOT NULL REFERENCES public.proveedores(id),
    compra_id BIGINT REFERENCES public.compras(id),
    usuario_id BIGINT NOT NULL REFERENCES public.usuarios(id),
    medio_pago VARCHAR(40) NOT NULL DEFAULT 'EFECTIVO',
    tipo VARCHAR(20) NOT NULL CHECK (tipo IN ('COMPRA', 'PAGO', 'AJUSTE')),
    monto NUMERIC(14,2) NOT NULL CHECK (monto > 0),
    saldo_anterior NUMERIC(14,2) NOT NULL,
    saldo_posterior NUMERIC(14,2) NOT NULL,
    comprobante VARCHAR(80),
    observaciones TEXT,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_mov_proveedor ON public.movimientos_proveedor (proveedor_id, creado_en DESC);

-- 3. Múltiples códigos de barras (EAN alternativos) por producto
CREATE TABLE IF NOT EXISTS public.producto_codigos_alternativos (
    id BIGSERIAL PRIMARY KEY,
    producto_id BIGINT NOT NULL REFERENCES public.productos(id) ON DELETE CASCADE,
    codigo_barras VARCHAR(80) NOT NULL,
    descripcion_presentacion VARCHAR(120),
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_producto_codigo_alt_lower
    ON public.producto_codigos_alternativos (LOWER(codigo_barras));

-- 4. Carpeta externa / nube para copia automática de backups
ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS backup_carpeta_externa TEXT;
