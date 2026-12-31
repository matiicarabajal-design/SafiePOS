-- 030: Monitor de Cajas y Terminales en Vivo (heartbeat, actividad en tiempo real y umbrales configurables)

ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS monitor_activa_segundos INT NOT NULL DEFAULT 30,
    ADD COLUMN IF NOT EXISTS monitor_parada_minutos INT NOT NULL DEFAULT 3,
    ADD COLUMN IF NOT EXISTS monitor_offline_segundos INT NOT NULL DEFAULT 45;

CREATE TABLE IF NOT EXISTS public.terminales_estado (
    sucursal_id BIGINT NOT NULL DEFAULT 1,
    numero_caja SMALLINT NOT NULL,
    nombre VARCHAR(120) NOT NULL,
    usuario_id BIGINT NULL REFERENCES public.usuarios(id) ON DELETE SET NULL,
    caja_id BIGINT NULL REFERENCES public.cajas(id) ON DELETE SET NULL,
    en_vista_pos BOOLEAN NOT NULL DEFAULT FALSE,
    items_en_carrito INT NOT NULL DEFAULT 0,
    ventas_offline_pendientes INT NOT NULL DEFAULT 0,
    ultimo_heartbeat_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ultima_actividad_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ip_origen VARCHAR(64) NULL,
    activo BOOLEAN NOT NULL DEFAULT TRUE,
    PRIMARY KEY (sucursal_id, numero_caja)
);

CREATE INDEX IF NOT EXISTS idx_terminales_estado_activo
    ON public.terminales_estado(sucursal_id, activo) WHERE activo = TRUE;
