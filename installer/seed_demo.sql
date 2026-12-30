BEGIN;

-- Categorías
INSERT INTO public.categorias (id, nombre, activo) VALUES
  (1, 'Almacén', true),
  (2, 'Bebidas', true),
  (3, 'Lácteos', true),
  (4, 'Panadería', true),
  (5, 'Verdulería', true),
  (6, 'Carnicería', true),
  (7, 'Limpieza', true),
  (8, 'Kiosco', true)
ON CONFLICT (id) DO NOTHING;

-- Proveedores
INSERT INTO public.proveedores (id, razon_social, cuit, telefono, email, activo) VALUES
  (1, 'Distribuidora del Norte S.A.', '30-71234567-9', '3644-421000', 'ventas@distnorte.com.ar', true),
  (2, 'Lácteos y Frescos Regionales S.R.L.', '30-70987654-1', '3644-435200', 'pedidos@lacteosreg.com.ar', true),
  (3, 'Mayorista Central Chaco', '30-68555444-3', '3644-418900', 'contacto@mayoristachaco.com.ar', true)
ON CONFLICT (id) DO NOTHING;

-- Productos (códigos internos simples 1001..1024 + códigos de barras)
INSERT INTO public.productos
  (id, categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida, es_pesable, iva_porcentaje, costo_actual, precio_venta, stock_minimo, activo, precio_costo)
VALUES
  (1,  1, '1001', '7790040123451', 'Yerba Mate Taragüi 1 Kg',           'UN', false, 21.00, 3200.00, 4500.00, 10.000, true, 3200.00),
  (2,  1, '1002', '7790070412342', 'Azúcar Ledesma 1 Kg',               'UN', false, 21.00,  950.00, 1450.00, 15.000, true,  950.00),
  (3,  1, '1003', '7790070501114', 'Aceite Girasol Cocinero 900 ml',    'UN', false, 21.00, 1850.00, 2650.00, 10.000, true, 1850.00),
  (4,  1, '1004', '7790070311027', 'Fideos Matarazzo Tallarín 500 g',   'UN', false, 21.00,  900.00, 1390.00, 15.000, true,  900.00),
  (5,  1, '1005', '7790150210010', 'Arroz Gallo Oro 1 Kg',              'UN', false, 21.00, 1600.00, 2350.00, 12.000, true, 1600.00),
  (6,  1, '1006', '7790070222019', 'Harina Pureza 0000 1 Kg',           'UN', false, 10.50,  820.00, 1250.00, 15.000, true,  820.00),
  (7,  1, '1007', '7790580112205', 'Puré de Tomate Arcor 520 g',        'UN', false, 21.00,  680.00, 1050.00, 20.000, true,  680.00),
  (8,  2, '1008', '7790895000997', 'Coca-Cola Original 2.25 L',         'UN', false, 21.00, 2400.00, 3400.00, 18.000, true, 2400.00),
  (9,  2, '1009', '7790895001024', 'Sprite Lima Limón 2.25 L',          'UN', false, 21.00, 2300.00, 3250.00, 12.000, true, 2300.00),
  (10, 2, '1010', '7791813420013', 'Agua Mineral Villavicencio 2 L',    'UN', false, 21.00,  900.00, 1400.00, 20.000, true,  900.00),
  (11, 2, '1011', '7792798001231', 'Cerveza Quilmes Clásica 1 L',       'UN', false, 21.00, 2100.00, 3100.00, 18.000, true, 2100.00),
  (12, 3, '1012', '7790742123015', 'Leche Entera La Serenísima 1 L',    'UN', false, 21.00, 1250.00, 1850.00, 15.000, true, 1250.00),
  (13, 3, '1013', '7790742330109', 'Manteca La Serenísima 200 g',       'UN', false, 21.00, 1950.00, 2800.00,  8.000, true, 1950.00),
  (14, 3, '1014', '7790742550200', 'Yogur Bebible Vainilla 1 L',        'UN', false, 21.00, 1500.00, 2200.00, 10.000, true, 1500.00),
  (15, 4, '1015', '2000000010150', 'Pan Francés (por Kg)',              'KG', true,  10.50, 1400.00, 2400.00,  5.000, true, 1400.00),
  (16, 4, '1016', '2000000010167', 'Facturas Surtidas (Docena)',        'UN', false, 10.50, 3200.00, 5200.00,  4.000, true, 3200.00),
  (17, 5, '1017', '2000000010174', 'Papa Negra (por Kg)',               'KG', true,  10.50,  650.00, 1100.00, 10.000, true,  650.00),
  (18, 5, '1018', '2000000010181', 'Tomate Redondo (por Kg)',           'KG', true,  10.50, 1300.00, 2200.00,  8.000, true, 1300.00),
  (19, 5, '1019', '2000000010198', 'Banana Ecuador (por Kg)',           'KG', true,  10.50, 1500.00, 2500.00,  8.000, true, 1500.00),
  (20, 6, '1020', '2000000010204', 'Carne Picada Común (por Kg)',       'KG', true,  10.50, 5800.00, 8200.00,  5.000, true, 5800.00),
  (21, 7, '1021', '7791290781016', 'Detergente Magistral 500 ml',       'UN', false, 21.00, 1650.00, 2450.00, 10.000, true, 1650.00),
  (22, 7, '1022', '7791293022109', 'Lavandina Ayudín Clásica 1 L',      'UN', false, 21.00,  850.00, 1350.00, 12.000, true,  850.00),
  (23, 8, '1023', '7790580991107', 'Alfajor Aguila Clásico',            'UN', false, 21.00,  800.00, 1300.00, 15.000, true,  800.00),
  (24, 8, '1024', '7790040998813', 'Galletitas Criollitas x3',          'UN', false, 21.00, 1100.00, 1650.00, 12.000, true, 1100.00)
ON CONFLICT (id) DO NOTHING;

-- Stock inicial en Sucursal 1 (Casa Central)
INSERT INTO public.stock (sucursal_id, producto_id, cantidad)
SELECT 1, id, CASE WHEN es_pesable THEN 25.000 ELSE 40.000 END
FROM public.productos
ON CONFLICT (sucursal_id, producto_id) DO NOTHING;

-- Sincronizar secuencias para futuros INSERT desde la app
SELECT setval('public.categorias_id_seq',  COALESCE((SELECT MAX(id) FROM public.categorias), 1),  true);
SELECT setval('public.proveedores_id_seq', COALESCE((SELECT MAX(id) FROM public.proveedores), 1), true);
SELECT setval('public.productos_id_seq',   COALESCE((SELECT MAX(id) FROM public.productos), 1),   true);

COMMIT;
