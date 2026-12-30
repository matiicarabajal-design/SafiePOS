-- ============================================================
-- 020: Blindaje multicaja en base de datos y cambio obligatorio de contraseña
-- ============================================================

-- 1. Impedir desde PostgreSQL que un mismo número de caja se abra dos veces
--    en una sucursal, o que un mismo cajero tenga dos cajas abiertas.
CREATE UNIQUE INDEX IF NOT EXISTS ux_cajas_terminal_abierta
    ON public.cajas (sucursal_id, numero_caja)
    WHERE estado = 'ABIERTA';

CREATE UNIQUE INDEX IF NOT EXISTS ux_cajas_usuario_abierta
    ON public.cajas (usuario_id)
    WHERE estado = 'ABIERTA';

-- 2. Exigir cambio de contraseña a usuarios existentes (al subir la política a 8+ caracteres)
--    y a usuarios creados o reseteados por un administrador.
ALTER TABLE public.usuarios
    ADD COLUMN IF NOT EXISTS debe_cambiar_password BOOLEAN NOT NULL DEFAULT FALSE;

UPDATE public.usuarios
SET debe_cambiar_password = TRUE
WHERE debe_cambiar_password = FALSE;
