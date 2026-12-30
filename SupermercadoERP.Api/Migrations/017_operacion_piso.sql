-- ============================================================
-- 017: Configuración operativa de piso (stock negativo,
--      arqueo ciego, tope DNI ARCA, facturación automática)
-- ============================================================

CREATE TABLE IF NOT EXISTS public.configuracion_operativa (
    id SMALLINT PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    permitir_venta_sin_stock BOOLEAN NOT NULL DEFAULT TRUE,
    arqueo_ciego_cajero BOOLEAN NOT NULL DEFAULT TRUE,
    tope_consumidor_final_sin_dni NUMERIC(14,2) NOT NULL DEFAULT 344488.00,
    facturar_automatico_al_cobrar BOOLEAN NOT NULL DEFAULT FALSE,
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO public.configuracion_operativa (id)
VALUES (1)
ON CONFLICT (id) DO NOTHING;
