using Npgsql;
using SupermercadoERP.Application.Promociones;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class FaseBCombosYPromosPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public FaseBCombosYPromosPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    [Fact]
    public void PromocionComboMotor_CalculaMix3x2ComboFijoYSegundaUnidadCorrectamente()
    {
        var hoy = new DateOnly(2026, 12, 31);

        // 1. Mix & Match 3x2 combinando 3 sabores distintos (categoría 10: Galletitas)
        var comboMix = new PromocionComboDto(
            Id: 1, Nombre: "3x2 Galletitas combinables", Tipo: "MIX_N_X_M",
            CantidadRequerida: 3, CantidadPaga: 2, PrecioCombo: null, PorcentajeDescuento: null,
            CategoriaId: 10, VigenteDesde: null, VigenteHasta: null, Activo: true, Items: []);

        var resMix = PromocionComboMotor.Evaluar([
            new CarritoLineaComboInput(101, 10, 1, 1500m),
            new CarritoLineaComboInput(102, 10, 1, 1200m), // más barata -> gratis
            new CarritoLineaComboInput(103, 10, 1, 1800m)
        ], [comboMix], hoy);

        Assert.Equal(1200m, resMix.DescuentoTotal);
        Assert.Equal(1200m, resMix.DescuentoPorProductoId[102]);
        Assert.Single(resMix.CombosAplicados);

        // 2. Combo Precio Fijo (Fernet $12000 + Coca $4000 = $16000 -> Combo $13500 -> ahorro $2500)
        var comboFijo = new PromocionComboDto(
            Id: 2, Nombre: "Combo Fernet + Coca", Tipo: "COMBO_FIJO",
            CantidadRequerida: 1, CantidadPaga: 1, PrecioCombo: 13500m, PorcentajeDescuento: null,
            CategoriaId: null, VigenteDesde: null, VigenteHasta: null, Activo: true,
            Items: [
                new PromocionComboItemDto(201, "Fernet 750ml", 1),
                new PromocionComboItemDto(202, "Coca 2.25L", 1)
            ]);

        var resFijo = PromocionComboMotor.Evaluar([
            new CarritoLineaComboInput(201, 5, 1, 12000m),
            new CarritoLineaComboInput(202, 5, 1, 4000m)
        ], [comboFijo], hoy);

        Assert.Equal(2500m, resFijo.DescuentoTotal);
        Assert.Equal(2500m, resFijo.DescuentoPorProductoId.Values.Sum());

        // 3. 2da unidad al 50% combinando productos del grupo
        var combo2da = new PromocionComboDto(
            Id: 3, Nombre: "2da al 50% Jugos", Tipo: "SEGUNDA_UNIDAD",
            CantidadRequerida: 2, CantidadPaga: 1, PrecioCombo: null, PorcentajeDescuento: 50m,
            CategoriaId: null, VigenteDesde: null, VigenteHasta: null, Activo: true,
            Items: [
                new PromocionComboItemDto(301, "Jugo Naranja", 1),
                new PromocionComboItemDto(302, "Jugo Manzana", 1)
            ]);

        var res2da = PromocionComboMotor.Evaluar([
            new CarritoLineaComboInput(301, 6, 1, 1000m),
            new CarritoLineaComboInput(302, 6, 1, 800m) // 50% de 800 = 400
        ], [combo2da], hoy);

        Assert.Equal(400m, res2da.DescuentoTotal);
        Assert.Equal(400m, res2da.DescuentoPorProductoId[302]);
    }

    [Fact]
    public async Task PromocionRepository_PersisteCombosYConfigAccesosRapidosEnPostgres()
    {
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();

        // Crear categoría y 2 productos reales
        long catId, p1, p2;
        await using (var cmd = new NpgsqlCommand("INSERT INTO public.categorias (nombre) VALUES (@n) RETURNING id;", conn))
        {
            cmd.Parameters.AddWithValue("n", $"CatCombo_{Guid.NewGuid():N}"[..16]);
            catId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO public.productos (categoria_id, codigo_interno, codigo_barras, descripcion, precio_venta, precio_costo, unidad_medida, activo)
            VALUES (@cat, @c1, @c1, 'Fernet Combo Test', 12000, 8000, 'UN', TRUE) RETURNING id;
            """, conn))
        {
            cmd.Parameters.AddWithValue("cat", catId);
            cmd.Parameters.AddWithValue("c1", $"CMB1_{Guid.NewGuid():N}"[..16]);
            p1 = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO public.productos (categoria_id, codigo_interno, codigo_barras, descripcion, precio_venta, precio_costo, unidad_medida, activo)
            VALUES (@cat, @c2, @c2, 'Coca Combo Test', 4000, 2500, 'UN', TRUE) RETURNING id;
            """, conn))
        {
            cmd.Parameters.AddWithValue("cat", catId);
            cmd.Parameters.AddWithValue("c2", $"CMB2_{Guid.NewGuid():N}"[..16]);
            p2 = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        var repo = new PromocionRepository(ds);
        var comboId = await repo.CrearComboAsync(new CrearPromocionComboDto(
            Nombre: "Combo Previa Test",
            Tipo: "COMBO_FIJO",
            CantidadRequerida: 1,
            CantidadPaga: 1,
            PrecioCombo: 13900m,
            PorcentajeDescuento: null,
            CategoriaId: null,
            VigenteDesde: null,
            VigenteHasta: null,
            Items: [new(p1, 1), new(p2, 1)]));

        var activos = await repo.ListarCombosAsync();
        var creado = Assert.Single(activos, c => c.Id == comboId);
        Assert.Equal("COMBO_FIJO", creado.Tipo);
        Assert.Equal(13900m, creado.PrecioCombo);
        Assert.Equal(2, creado.Items.Count);

        // Validar cálculo con datos persistidos
        var eval = PromocionComboMotor.Evaluar([
            new(p1, null, 1, 12000m),
            new(p2, null, 1, 4000m)
        ], activos, DateOnly.FromDateTime(DateTime.Today));
        Assert.Equal(2100m, eval.DescuentoTotal);

        Assert.True(await repo.DesactivarComboAsync(comboId));
        var trasBaja = await repo.ListarCombosAsync();
        Assert.DoesNotContain(trasBaja, c => c.Id == comboId);
    }
}
