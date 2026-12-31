-- ============================================================
-- 022: Huella de idempotencia en ventas, desglose de descuento
--      a cuenta corriente en devoluciones y anulación post-cierre de caja
-- ============================================================

-- 1. Falla 1: Huella SHA-256 del contenido de la venta para rechazar reintentos con contenido modificado
ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS idempotency_hash VARCHAR(64) NULL;

-- 2. Falla 2: Registrar en devoluciones cuánto redujo deuda en Cuenta Corriente vs cuánto salió por otro medio
ALTER TABLE public.devoluciones
    ADD COLUMN IF NOT EXISTS monto_descontado_cc NUMERIC(14,2) NOT NULL DEFAULT 0.00
    CHECK (monto_descontado_cc >= 0);

UPDATE public.devoluciones
SET monto_descontado_cc = total_reintegrado
WHERE medio_pago_id = 6
  AND monto_descontado_cc = 0
  AND total_reintegrado > 0;

-- 3. Falla 3: Preservar arqueo de cajas ya cerradas y registrar egreso en la caja actual al anular post-cierre
ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS caja_anulacion_id BIGINT NULL REFERENCES public.cajas(id);

ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS anulada_post_cierre BOOLEAN NOT NULL DEFAULT FALSE;

ALTER TABLE public.movimientos_caja
    DROP CONSTRAINT IF EXISTS movimientos_caja_categoria_check;

ALTER TABLE public.movimientos_caja
    ADD CONSTRAINT movimientos_caja_categoria_check
    CHECK (categoria IN ('RETIRO', 'PROVEEDOR', 'GASTO', 'REFUERZO', 'ANULACION', 'OTRO'));
