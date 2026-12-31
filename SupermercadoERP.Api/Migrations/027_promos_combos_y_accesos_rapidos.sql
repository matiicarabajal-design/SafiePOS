-- 027: Accesos rápidos configurables del POS + Combos y Promociones Cruzadas (Mix & Match / Combo Fijo / 2da Unidad)

ALTER TABLE public.configuracion_operativa
    ADD COLUMN IF NOT EXISTS accesos_rapidos_pos TEXT NOT NULL
    DEFAULT 'Panadería:Pan,Verdulería:Verdura,Bolsa:Bolsa,Hielo:Hielo,Carnicería:Carne,Bebidas:Bebida';

CREATE TABLE IF NOT EXISTS public.promocion_combos (
    id BIGSERIAL PRIMARY KEY,
    nombre VARCHAR(140) NOT NULL,
    tipo VARCHAR(30) NOT NULL, -- 'MIX_N_X_M' | 'COMBO_FIJO' | 'SEGUNDA_UNIDAD'
    cantidad_requerida INT NOT NULL DEFAULT 2,
    cantidad_paga INT NOT NULL DEFAULT 1,
    precio_combo NUMERIC(12,2) NULL,
    porcentaje_descuento NUMERIC(5,2) NULL,
    categoria_id BIGINT NULL REFERENCES public.categorias(id) ON DELETE SET NULL,
    vigente_desde DATE NULL,
    vigente_hasta DATE NULL,
    activo BOOLEAN NOT NULL DEFAULT TRUE,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_promocion_combos_tipo CHECK (tipo IN ('MIX_N_X_M', 'COMBO_FIJO', 'SEGUNDA_UNIDAD'))
);

CREATE TABLE IF NOT EXISTS public.promocion_combo_items (
    id BIGSERIAL PRIMARY KEY,
    combo_id BIGINT NOT NULL REFERENCES public.promocion_combos(id) ON DELETE CASCADE,
    producto_id BIGINT NOT NULL REFERENCES public.productos(id) ON DELETE CASCADE,
    cantidad_requerida INT NOT NULL DEFAULT 1,
    CONSTRAINT uq_promocion_combo_item UNIQUE (combo_id, producto_id)
);

CREATE INDEX IF NOT EXISTS idx_promocion_combos_activo
    ON public.promocion_combos(activo) WHERE activo = TRUE;
CREATE INDEX IF NOT EXISTS idx_promocion_combo_items_combo
    ON public.promocion_combo_items(combo_id);
