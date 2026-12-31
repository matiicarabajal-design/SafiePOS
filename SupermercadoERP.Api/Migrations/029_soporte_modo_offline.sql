-- 029: Soporte de Modo Offline en cajas (trazabilidad de ventas offline y cola de conflictos de caja cerrada)

ALTER TABLE public.ventas
    ADD COLUMN IF NOT EXISTS origen_offline BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS fecha_hora_local TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS alerta_offline TEXT NULL;

CREATE TABLE IF NOT EXISTS public.conflictos_offline (
    id BIGSERIAL PRIMARY KEY,
    terminal_nombre VARCHAR(120) NOT NULL,
    usuario_id BIGINT NOT NULL REFERENCES public.usuarios(id),
    caja_id_original BIGINT NULL,
    idempotency_key UUID NOT NULL UNIQUE,
    payload_json TEXT NOT NULL,
    total_estimado NUMERIC(12,2) NOT NULL DEFAULT 0,
    motivo TEXT NOT NULL,
    estado VARCHAR(20) NOT NULL DEFAULT 'PENDIENTE', -- PENDIENTE | RESUELTO | DESCARTADO
    resuelto_por_usuario_id BIGINT NULL REFERENCES public.usuarios(id),
    observacion_resolucion TEXT NULL,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    resuelto_en TIMESTAMPTZ NULL,
    CONSTRAINT ck_conflictos_offline_estado CHECK (estado IN ('PENDIENTE', 'RESUELTO', 'DESCARTADO'))
);

CREATE INDEX IF NOT EXISTS idx_conflictos_offline_estado
    ON public.conflictos_offline(estado, creado_en DESC);
