-- ============================================================
-- 023: Política configurable de anulación de fiados pagados en parte
--      y soporte de saldo a favor (saldo_actual negativo) en clientes
-- ============================================================

-- 1. Permitir saldo_actual negativo en clientes para representar saldo a favor (crédito del cliente)
ALTER TABLE public.clientes
    DROP CONSTRAINT IF EXISTS clientes_saldo_actual_check;

-- 2. Política operativa elegible en el instalador y editable por ADMIN:
--    - ELEGIBLE: el supervisor elige en cada anulación entre saldo a favor o devolución en efectivo
--    - SALDO_A_FAVOR: acredita automáticamente lo ya pagado como saldo a favor en cuenta corriente
--    - DEVOLVER_EFECTIVO: cancela la deuda restante y registra egreso en efectivo en la caja abierta actual
--    - SOLO_DEVOLUCIONES: bloquea la anulación directa de fiados ya abonados y redirige a Devoluciones
ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS politica_anulacion_fiado_pagado VARCHAR(30) NOT NULL DEFAULT 'ELEGIBLE';

ALTER TABLE public.configuracion_operativa
    DROP CONSTRAINT IF EXISTS configuracion_operativa_politica_fiado_check;

ALTER TABLE public.configuracion_operativa
    ADD CONSTRAINT configuracion_operativa_politica_fiado_check
    CHECK (politica_anulacion_fiado_pagado IN ('SALDO_A_FAVOR', 'DEVOLVER_EFECTIVO', 'ELEGIBLE', 'SOLO_DEVOLUCIONES'));
