-- Elimina el rol legado REPOSITOR si ningún usuario lo tiene asignado
DELETE FROM public.roles r
WHERE UPPER(r.nombre) = 'REPOSITOR'
  AND NOT EXISTS (SELECT 1 FROM public.usuarios u WHERE u.rol_id = r.id);
