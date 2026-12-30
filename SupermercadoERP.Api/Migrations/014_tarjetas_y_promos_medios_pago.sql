CREATE TABLE IF NOT EXISTS public.tarjetas_submedios (
    id BIGSERIAL PRIMARY KEY,
    medio_pago_id SMALLINT NOT NULL REFERENCES public.medios_pago(id),
    nombre VARCHAR(80) NOT NULL,
    descuento_porcentaje NUMERIC(5,2) NOT NULL DEFAULT 0.00 CHECK (descuento_porcentaje >= 0 AND descuento_porcentaje <= 100),
    dias_vigencia VARCHAR(40) NOT NULL DEFAULT 'TODOS',
    activa BOOLEAN NOT NULL DEFAULT TRUE,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (medio_pago_id, nombre)
);

ALTER TABLE public.pagos
    ADD COLUMN IF NOT EXISTS tarjeta_id BIGINT REFERENCES public.tarjetas_submedios(id);

CREATE INDEX IF NOT EXISTS idx_pagos_tarjeta_id ON public.pagos(tarjeta_id);

-- Semilla inicial según los medios de pago existentes
INSERT INTO public.tarjetas_submedios (medio_pago_id, nombre, descuento_porcentaje, dias_vigencia, activa)
SELECT mp.id, t.nombre, 0.00, 'TODOS', TRUE
FROM public.medios_pago mp
CROSS JOIN (VALUES ('Visa Crédito'), ('Mastercard Crédito'), ('Naranja X'), ('Cabal'), ('American Express')) AS t(nombre)
WHERE UPPER(mp.nombre) LIKE '%CREDITO%' OR UPPER(mp.nombre) LIKE '%CRÉDITO%'
ON CONFLICT (medio_pago_id, nombre) DO NOTHING;

INSERT INTO public.tarjetas_submedios (medio_pago_id, nombre, descuento_porcentaje, dias_vigencia, activa)
SELECT mp.id, t.nombre, 0.00, 'TODOS', TRUE
FROM public.medios_pago mp
CROSS JOIN (VALUES ('Visa Débito'), ('Mastercard Débito'), ('Maestro')) AS t(nombre)
WHERE UPPER(mp.nombre) LIKE '%DEBITO%' OR UPPER(mp.nombre) LIKE '%DÉBITO%'
ON CONFLICT (medio_pago_id, nombre) DO NOTHING;

INSERT INTO public.tarjetas_submedios (medio_pago_id, nombre, descuento_porcentaje, dias_vigencia, activa)
SELECT mp.id, t.nombre, 0.00, 'TODOS', TRUE
FROM public.medios_pago mp
CROSS JOIN (VALUES ('Mercado Pago'), ('MODO'), ('Transferencia Bancaria')) AS t(nombre)
WHERE UPPER(mp.nombre) LIKE '%QR%' OR UPPER(mp.nombre) LIKE '%TRANSFER%'
ON CONFLICT (medio_pago_id, nombre) DO NOTHING;
