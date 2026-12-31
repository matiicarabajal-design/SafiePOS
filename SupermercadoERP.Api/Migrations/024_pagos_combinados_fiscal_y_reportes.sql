-- ============================================================
-- 024: Pagos combinados (reversas y contracargos pendientes)
--      y contingencia fiscal ARCA para Notas de Crédito
-- ============================================================

-- 1. Formalizar y extender cola_contingencia_fiscal para soportar FACTURA y NOTA_CREDITO (total o parcial por devolucion_id)
CREATE TABLE IF NOT EXISTS public.cola_contingencia_fiscal (
    id BIGSERIAL PRIMARY KEY,
    venta_id BIGINT NOT NULL,
    estado VARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
    intentos INT NOT NULL DEFAULT 1,
    ultimo_error TEXT NOT NULL DEFAULT '',
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE public.cola_contingencia_fiscal
    DROP CONSTRAINT IF EXISTS cola_contingencia_fiscal_venta_id_key;

ALTER TABLE public.cola_contingencia_fiscal
    ADD COLUMN IF NOT EXISTS tipo_comprobante VARCHAR(20) NOT NULL DEFAULT 'FACTURA';

ALTER TABLE public.cola_contingencia_fiscal
    ADD COLUMN IF NOT EXISTS devolucion_id BIGINT NULL REFERENCES public.devoluciones(id);

ALTER TABLE public.cola_contingencia_fiscal
    ADD COLUMN IF NOT EXISTS monto NUMERIC(14,2) NULL;

ALTER TABLE public.cola_contingencia_fiscal
    DROP CONSTRAINT IF EXISTS cola_contingencia_fiscal_tipo_check;

ALTER TABLE public.cola_contingencia_fiscal
    ADD CONSTRAINT cola_contingencia_fiscal_tipo_check
    CHECK (tipo_comprobante IN ('FACTURA', 'NOTA_CREDITO'));

CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_factura_venta
    ON public.cola_contingencia_fiscal (venta_id)
    WHERE tipo_comprobante = 'FACTURA';

CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_nc_anulacion
    ON public.cola_contingencia_fiscal (venta_id)
    WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NULL;

CREATE UNIQUE INDEX IF NOT EXISTS uq_contingencia_nc_devolucion
    ON public.cola_contingencia_fiscal (devolucion_id)
    WHERE tipo_comprobante = 'NOTA_CREDITO' AND devolucion_id IS NOT NULL;

-- 2. Referencia de reversa electrónica en devoluciones (lote / cupón / ID de operación MP/Posnet)
ALTER TABLE public.devoluciones
    ADD COLUMN IF NOT EXISTS referencia_reversa VARCHAR(120) NULL;

-- 3. Registro de contracargos / reversas electrónicas pendientes al anular ventas con pagos electrónicos
CREATE TABLE IF NOT EXISTS public.contracargos_pendientes (
    id BIGSERIAL PRIMARY KEY,
    venta_id BIGINT NOT NULL REFERENCES public.ventas(id) ON DELETE RESTRICT,
    devolucion_id BIGINT NULL REFERENCES public.devoluciones(id) ON DELETE RESTRICT,
    medio_pago_id SMALLINT NOT NULL REFERENCES public.medios_pago(id),
    monto NUMERIC(14,2) NOT NULL CHECK (monto > 0),
    referencia_original VARCHAR(120) NULL,
    estado VARCHAR(20) NOT NULL DEFAULT 'PENDIENTE'
        CHECK (estado IN ('PENDIENTE', 'RESUELTO', 'DESCARTADO')),
    referencia_reversa VARCHAR(120) NULL,
    observaciones VARCHAR(250) NULL,
    creado_por BIGINT NOT NULL REFERENCES public.usuarios(id),
    creado_en TIMESTAMPTZ NOT NULL DEFAULT now(),
    resuelto_por BIGINT NULL REFERENCES public.usuarios(id),
    resuelto_en TIMESTAMPTZ NULL
);

CREATE INDEX IF NOT EXISTS idx_contracargos_venta ON public.contracargos_pendientes(venta_id);
CREATE INDEX IF NOT EXISTS idx_contracargos_estado ON public.contracargos_pendientes(estado);
