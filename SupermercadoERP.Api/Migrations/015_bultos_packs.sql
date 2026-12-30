CREATE TABLE IF NOT EXISTS public.producto_bultos (
    id BIGSERIAL PRIMARY KEY,
    producto_id BIGINT NOT NULL REFERENCES public.productos(id) ON DELETE CASCADE,
    codigo_bulto VARCHAR(60) NOT NULL UNIQUE,
    nombre_bulto VARCHAR(120) NOT NULL,
    unidades_por_bulto NUMERIC(12,3) NOT NULL CHECK (unidades_por_bulto > 0),
    activo BOOLEAN NOT NULL DEFAULT TRUE,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_producto_bultos_codigo ON public.producto_bultos(codigo_bulto) WHERE activo = TRUE;
