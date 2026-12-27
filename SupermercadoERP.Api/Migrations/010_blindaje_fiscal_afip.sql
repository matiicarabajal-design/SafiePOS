-- Blindaje fiscal AFIP/ARCA:
-- 1) Evita doble factura activa/pendiente para una misma venta
-- 2) Evita doble nota de crédito activa/pendiente para una misma devolución
-- 3) Vincula Notas de Crédito con su comprobante original (CbtesAsoc)

ALTER TABLE public.comprobantes_fiscales
    ADD COLUMN IF NOT EXISTS comprobante_asociado_id BIGINT REFERENCES public.comprobantes_fiscales(id);

CREATE UNIQUE INDEX IF NOT EXISTS uq_comprobante_venta_activo
    ON public.comprobantes_fiscales (venta_id)
    WHERE venta_id IS NOT NULL
      AND devolucion_id IS NULL
      AND resultado IN ('PENDIENTE', 'APROBADO');

CREATE UNIQUE INDEX IF NOT EXISTS uq_comprobante_devolucion_activo
    ON public.comprobantes_fiscales (devolucion_id)
    WHERE devolucion_id IS NOT NULL
      AND resultado IN ('PENDIENTE', 'APROBADO');
