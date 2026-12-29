-- Asegura la existencia del rol SUPERVISOR en bases existentes y nuevas
SELECT pg_catalog.setval(
    pg_get_serial_sequence('public.roles', 'id'),
    GREATEST((SELECT COALESCE(MAX(id), 1) FROM public.roles), 1),
    true
);

INSERT INTO public.roles (nombre)
SELECT 'SUPERVISOR'
WHERE NOT EXISTS (
    SELECT 1 FROM public.roles WHERE UPPER(nombre) = 'SUPERVISOR'
);
