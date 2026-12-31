-- 026: Modo Cajero opcional para ADMIN (por defecto OFF: ADMIN opera en Back-Office ejecutivo)
ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS admin_modo_cajero BOOLEAN NOT NULL DEFAULT FALSE;
