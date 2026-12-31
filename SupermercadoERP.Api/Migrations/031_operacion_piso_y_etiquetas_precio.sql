-- 031: Tope de efectivo en cajón para Monitor de Cajas y seguimiento automático de cambios de precio para Etiquetas de Góndola

ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS monitor_tope_efectivo NUMERIC(14,2) NOT NULL DEFAULT 0;

ALTER TABLE public.productos
    ADD COLUMN IF NOT EXISTS precio_actualizado_en TIMESTAMPTZ NULL;

CREATE INDEX IF NOT EXISTS idx_productos_precio_actualizado_en
    ON public.productos(precio_actualizado_en DESC)
    WHERE activo = TRUE AND precio_actualizado_en IS NOT NULL;

CREATE OR REPLACE FUNCTION public.fn_productos_marcar_precio_actualizado()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.precio_actualizado_en IS NULL THEN
            NEW.precio_actualizado_en := NOW();
        END IF;
        RETURN NEW;
    ELSIF TG_OP = 'UPDATE' THEN
        IF NEW.precio_venta IS DISTINCT FROM OLD.precio_venta THEN
            NEW.precio_actualizado_en := NOW();
        END IF;
        RETURN NEW;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_productos_precio_actualizado ON public.productos;
CREATE TRIGGER trg_productos_precio_actualizado
    BEFORE INSERT OR UPDATE OF precio_venta ON public.productos
    FOR EACH ROW
    EXECUTE FUNCTION public.fn_productos_marcar_precio_actualizado();
