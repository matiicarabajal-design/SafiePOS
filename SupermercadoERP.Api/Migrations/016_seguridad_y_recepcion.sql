-- ============================================================
-- 016: Blindaje de seguridad fiscal (certificado cifrado) y
--      migración formal de columnas/tablas antes creadas en runtime
-- ============================================================

-- 1. Ampliar columna de contraseña del certificado PFX para soportar texto cifrado (Data Protection)
ALTER TABLE public.configuracion_fiscal
    ALTER COLUMN certificado_password TYPE TEXT;

-- 2. Formalizar columnas que antes se agregaban en runtime en RecepcionController
ALTER TABLE public.productos
    ADD COLUMN IF NOT EXISTS marca VARCHAR(120),
    ADD COLUMN IF NOT EXISTS impuesto_provincial_porcentaje NUMERIC(5,2) NOT NULL DEFAULT 0.00,
    ADD COLUMN IF NOT EXISTS margen_porcentaje NUMERIC(7,2) NOT NULL DEFAULT 0.00;

-- 3. Formalizar tabla configuracion_alertas (antes creada en runtime en LotesController)
CREATE TABLE IF NOT EXISTS public.configuracion_alertas (
    id INT PRIMARY KEY,
    dias_alerta_vencimiento INT NOT NULL DEFAULT 30,
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO public.configuracion_alertas (id, dias_alerta_vencimiento)
VALUES (1, 30)
ON CONFLICT (id) DO NOTHING;
