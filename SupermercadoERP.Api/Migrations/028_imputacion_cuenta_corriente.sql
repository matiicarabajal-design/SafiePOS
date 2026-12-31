-- 028: Cuenta Corriente con imputación por comprobante (FIFO automático por defecto + imputación explícita opcional)

ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS saldo_pendiente_cc NUMERIC(12,2) NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS public.cliente_imputaciones (
    id BIGSERIAL PRIMARY KEY,
    cliente_id BIGINT NOT NULL REFERENCES public.clientes(id) ON DELETE CASCADE,
    movimiento_pago_id BIGINT NOT NULL REFERENCES public.movimientos_cuenta_corriente(id) ON DELETE CASCADE,
    venta_id BIGINT NOT NULL REFERENCES public.ventas(id) ON DELETE CASCADE,
    monto_imputado NUMERIC(12,2) NOT NULL CHECK (monto_imputado > 0),
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_ventas_cliente_saldo_cc
    ON public.ventas(cliente_id, creado_en, id)
    WHERE saldo_pendiente_cc > 0;

CREATE INDEX IF NOT EXISTS idx_cliente_imputaciones_cliente
    ON public.cliente_imputaciones(cliente_id, creado_en DESC);

CREATE INDEX IF NOT EXISTS idx_cliente_imputaciones_venta
    ON public.cliente_imputaciones(venta_id);
