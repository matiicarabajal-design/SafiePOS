-- ============================================================
-- 019: Bloque 3 - Gastos operativos (resultado neto real) y
--      Configuración de QR Dinámico Mercado Pago
-- ============================================================

CREATE TABLE IF NOT EXISTS public.gastos_operativos (
    id BIGSERIAL PRIMARY KEY,
    fecha DATE NOT NULL DEFAULT CURRENT_DATE,
    categoria VARCHAR(40) NOT NULL DEFAULT 'OTROS',
    descripcion VARCHAR(250) NOT NULL,
    monto NUMERIC(14,2) NOT NULL CHECK (monto > 0),
    medio_pago VARCHAR(40) NOT NULL DEFAULT 'EFECTIVO',
    usuario_id BIGINT NOT NULL REFERENCES public.usuarios(id),
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_gastos_fecha ON public.gastos_operativos (fecha DESC);

CREATE TABLE IF NOT EXISTS public.configuracion_mercadopago (
    id SMALLINT PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    habilitado BOOLEAN NOT NULL DEFAULT FALSE,
    access_token_cifrado TEXT,
    user_id VARCHAR(60),
    external_pos_id VARCHAR(80),
    external_store_id VARCHAR(80),
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO public.configuracion_mercadopago (id)
VALUES (1)
ON CONFLICT (id) DO NOTHING;
