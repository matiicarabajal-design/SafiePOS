-- ============================================================
-- 025: Índices para catálogo masivo (5.000 - 15.000+ productos)
--      Acelera escaneo de códigos de barras principales/alternativos
--      y búsquedas por descripción en caja
-- ============================================================

CREATE INDEX IF NOT EXISTS idx_productos_codigo_barras_lower
    ON public.productos (LOWER(codigo_barras))
    WHERE codigo_barras IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_codigos_alt_lower
    ON public.producto_codigos_alternativos (LOWER(codigo_barras));

CREATE INDEX IF NOT EXISTS idx_productos_activo_desc_lower
    ON public.productos (activo, LOWER(descripcion));
