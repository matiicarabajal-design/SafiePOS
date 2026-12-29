CREATE TABLE IF NOT EXISTS historial_ajustes_precios_detalle (
    id BIGSERIAL PRIMARY KEY,
    historial_id BIGINT NOT NULL REFERENCES historial_ajustes_precios(id) ON DELETE CASCADE,
    producto_id BIGINT NOT NULL REFERENCES productos(id),
    precio_anterior NUMERIC(14,2) NOT NULL,
    precio_nuevo NUMERIC(14,2) NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_hist_ajustes_det_hist
    ON historial_ajustes_precios_detalle (historial_id);

CREATE INDEX IF NOT EXISTS idx_hist_ajustes_det_prod_hist
    ON historial_ajustes_precios_detalle (producto_id, historial_id);
