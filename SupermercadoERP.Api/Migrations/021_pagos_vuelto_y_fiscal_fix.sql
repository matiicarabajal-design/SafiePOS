-- ============================================================
-- 021: Registro explícito de monto_recibido/vuelto en ventas
--      y corrección de índice único fiscal para Notas de Crédito por anulación
-- ============================================================

-- 1. Registrar monto recibido y vuelto en ventas manteniendo pagos.monto neto para arqueo exacto
ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS monto_recibido NUMERIC(14,2) NULL;

ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS vuelto NUMERIC(14,2) NOT NULL DEFAULT 0.00
    CHECK (vuelto >= 0);

-- 2. Corregir uq_comprobante_venta_activo: debe aplicar solo a FACTURAS (comprobante_asociado_id IS NULL)
--    para no bloquear la Nota de Crédito por anulación (devolucion_id IS NULL y comprobante_asociado_id IS NOT NULL).
DROP INDEX IF EXISTS public.uq_comprobante_venta_activo;

CREATE UNIQUE INDEX IF NOT EXISTS uq_comprobante_venta_activo
    ON public.comprobantes_fiscales (venta_id)
    WHERE venta_id IS NOT NULL
      AND devolucion_id IS NULL
      AND comprobante_asociado_id IS NULL
      AND resultado IN ('PENDIENTE', 'APROBADO');

-- 3. Evitar doble Nota de Crédito activa/pendiente por anulación total de una misma venta
CREATE UNIQUE INDEX IF NOT EXISTS uq_comprobante_nc_anulacion_activo
    ON public.comprobantes_fiscales (venta_id)
    WHERE venta_id IS NOT NULL
      AND devolucion_id IS NULL
      AND comprobante_asociado_id IS NOT NULL
      AND resultado IN ('PENDIENTE', 'APROBADO');

-- 4. Permitir reemitir un numero_comprobante cuyo intento anterior quedó RECHAZADO
--    (antes la constraint incondicional bloqueaba permanentemente el punto de venta tras un corte/rechazo).
ALTER TABLE public.comprobantes_fiscales
    DROP CONSTRAINT IF EXISTS uq_comprobante_pv_tipo_nro;

CREATE UNIQUE INDEX IF NOT EXISTS uq_comprobante_pv_tipo_nro
    ON public.comprobantes_fiscales (modo, punto_venta, tipo_comprobante_afip, numero_comprobante)
    WHERE resultado IN ('PENDIENTE', 'APROBADO');

-- 5. Ampliar columna cae para alojar identificadores explícitos de modo SIMULADO (inconfundibles con un CAE real)
ALTER TABLE public.comprobantes_fiscales
    ALTER COLUMN cae TYPE VARCHAR(40);

-- 6. Permitir estado_fiscal = 'ANULADA_NC' al emitir Nota de Crédito por anulación
ALTER TABLE public.ventas
    DROP CONSTRAINT IF EXISTS ventas_estado_fiscal_check;

ALTER TABLE public.ventas
    ADD CONSTRAINT ventas_estado_fiscal_check
    CHECK (estado_fiscal IN ('PENDIENTE', 'FACTURADA', 'ERROR', 'ANULADA_NC'));
