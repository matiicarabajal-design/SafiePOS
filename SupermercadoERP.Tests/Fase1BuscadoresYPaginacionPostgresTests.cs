using Npgsql;
using SupermercadoERP.Application.Cajas;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class Fase1BuscadoresYPaginacionPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public Fase1BuscadoresYPaginacionPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    private async Task<long> CrearUsuarioAsync(string username, string rol = "SUPERVISOR")
    {
        var auth = new AuthRepository(_db.ConnectionString);
        var hash = BCrypt.Net.BCrypt.HashPassword("ClaveSegura1", workFactor: 4);
        return (await auth.CrearUsuarioAsync(username, hash, rol, debeCambiarPassword: false))!.Value;
    }

    private async Task<(long CatId, long ProdId)> CrearProductoAsync(string prefijo, string ean, decimal precio = 1000m)
    {
        await using var conn = new NpgsqlConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmdCat = new NpgsqlCommand("INSERT INTO categorias (nombre, activo) VALUES (@n, TRUE) RETURNING id;", conn);
        cmdCat.Parameters.AddWithValue("n", $"Cat_{prefijo}");
        var catId = Convert.ToInt64(await cmdCat.ExecuteScalarAsync());

        await using var cmdProd = new NpgsqlCommand("""
            INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                   es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
            VALUES (@cat, @ci, @cb, @desc, 'UN', FALSE, 21.00, 500, @precio, 1, TRUE, 500)
            RETURNING id;
            """, conn);
        cmdProd.Parameters.AddWithValue("cat", catId);
        cmdProd.Parameters.AddWithValue("ci", $"CI_{prefijo}");
        cmdProd.Parameters.AddWithValue("cb", ean);
        cmdProd.Parameters.AddWithValue("desc", $"ArticuloUnico {prefijo}");
        cmdProd.Parameters.AddWithValue("precio", precio);
        var prodId = Convert.ToInt64(await cmdProd.ExecuteScalarAsync());

        await using var cmdStock = new NpgsqlCommand("INSERT INTO stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, 50);", conn);
        cmdStock.Parameters.AddWithValue("p", prodId);
        await cmdStock.ExecuteNonQueryAsync();

        return (catId, prodId);
    }

    [Fact]
    public async Task Ventas_BuscarConFiltrosYPaginacion_FiltraPorTicketClienteEstadoMedioYFechas()
    {
        var tag = $"f1v_{Guid.NewGuid():N}"[..10];
        var uid = await CrearUsuarioAsync($"{tag}_sup");
        var (_, prodId) = await CrearProductoAsync(tag, $"77971{Random.Shared.Next(10000000, 99999999)}");
        var cajaRepo = new CajaRepository(_db.ConnectionString);
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var clienteRepo = new ClienteRepository(_db.ConnectionString);

        var cliId = await clienteRepo.CrearAsync(new CrearClienteDto($"Panaderia {tag}", "20123456789", null, null, null, 50000m));
        var cajaId = await cajaRepo.AbrirAsync(new AbrirCajaDto(1, uid, (short)Random.Shared.Next(8710, 8850), 1000m));

        try
        {
            // Venta 1: Efectivo + Cliente
            var v1 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 1m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(1, 1000m, null)],
                ClienteId: cliId));

            // Venta 2: Débito + Cliente (luego se anula)
            var v2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 2m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(2, 2000m, "REF-2")],
                ClienteId: cliId));
            Assert.True(await ventaRepo.AnularVentaAsync(v2.Id, uid, "Anulada test filtro"));

            // Venta 3: QR + Cliente
            var v3 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
                1, cajaId, uid, Guid.NewGuid(), 0m,
                [new RegistrarVentaItemDto(prodId, 3m, 1000m, 500m, 21m)],
                [new RegistrarVentaPagoDto(4, 3000m, "QR-3")],
                ClienteId: cliId));

            // 1. Buscar por #ticket exacto
            var byId = await ventaRepo.BuscarAsync(new BuscarVentasFiltroDto(Busqueda: $"#{v1.Id}"));
            var itemV1 = Assert.Single(byId.Items);
            Assert.Equal(v1.Id, itemV1.Id);
            Assert.Contains(tag, itemV1.ClienteNombre ?? "");
            Assert.Contains("EFECTIVO", itemV1.MediosPagoResumen ?? "", StringComparison.OrdinalIgnoreCase);

            // 2. Buscar por nombre de cliente + estado ANULADA -> solo v2
            var byAnul = await ventaRepo.BuscarAsync(new BuscarVentasFiltroDto(Busqueda: tag, Estado: "ANULADA"));
            Assert.Single(byAnul.Items);
            Assert.Equal(v2.Id, byAnul.Items[0].Id);

            // 3. Buscar por cliente + medio QR (4) -> solo v3
            var byQr = await ventaRepo.BuscarAsync(new BuscarVentasFiltroDto(ClienteId: cliId, MedioPagoId: 4));
            Assert.Single(byQr.Items);
            Assert.Equal(v3.Id, byQr.Items[0].Id);

            // 4. Paginación: 3 ventas del cliente con pageSize=2 -> página 1 (2 ítems), página 2 (1 ítem)
            var hoy = DateOnly.FromDateTime(DateTime.Now);
            var p1 = await ventaRepo.BuscarAsync(new BuscarVentasFiltroDto(ClienteId: cliId, Desde: hoy, Hasta: hoy, Page: 1, PageSize: 2));
            Assert.Equal(3, p1.TotalRegistros);
            Assert.Equal(2, p1.TotalPaginas);
            Assert.Equal(2, p1.Items.Count);

            var p2 = await ventaRepo.BuscarAsync(new BuscarVentasFiltroDto(ClienteId: cliId, Desde: hoy, Hasta: hoy, Page: 2, PageSize: 2));
            Assert.Single(p2.Items);
            Assert.Equal(v1.Id, p2.Items[0].Id);
        }
        finally
        {
            await cajaRepo.CerrarAsync(cajaId, 2000m);
        }
    }

    [Fact]
    public async Task Productos_BuscarPaginado_EncuentraPorDescripcionCodigoAlternativoYCategoria()
    {
        var tag = $"f1p_{Guid.NewGuid():N}"[..10];
        var eanMain = $"77972{Random.Shared.Next(10000000, 99999999)}";
        var eanAlt = $"77973{Random.Shared.Next(10000000, 99999999)}";
        var (catId, prodId) = await CrearProductoAsync(tag, eanMain, 1450m);

        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmdAlt = new NpgsqlCommand(
                "INSERT INTO producto_codigos_alternativos (producto_id, codigo_barras) VALUES (@p, @c);", conn);
            cmdAlt.Parameters.AddWithValue("p", prodId);
            cmdAlt.Parameters.AddWithValue("c", eanAlt);
            await cmdAlt.ExecuteNonQueryAsync();

            for (int i = 1; i <= 4; i++)
            {
                await using var cmdP = new NpgsqlCommand("""
                    INSERT INTO productos (categoria_id, codigo_interno, codigo_barras, descripcion, unidad_medida,
                                           es_pesable, iva_porcentaje, precio_costo, precio_venta, stock_minimo, activo, costo_actual)
                    VALUES (@cat, @ci, @cb, @desc, 'UN', FALSE, 21, 100, 200, 1, TRUE, 100);
                    """, conn);
                cmdP.Parameters.AddWithValue("cat", catId);
                cmdP.Parameters.AddWithValue("ci", $"CI_{tag}_{i}");
                cmdP.Parameters.AddWithValue("cb", $"77974{Random.Shared.Next(10000000, 99999999)}");
                cmdP.Parameters.AddWithValue("desc", $"LoteCat {tag} #{i}");
                await cmdP.ExecuteNonQueryAsync();
            }
        }

        var prodRepo = new ProductoRepository(_db.ConnectionString);

        // 1. Por código alternativo exacto
        var resAlt = await prodRepo.BuscarPaginadoAsync(busqueda: eanAlt, page: 1, pageSize: 10);
        var found = Assert.Single(resAlt.Items);
        Assert.Equal(prodId, found.Id);

        // 2. Por categoría con paginación (5 productos en catId, pageSize=2 -> 3 páginas)
        var pg1 = await prodRepo.BuscarPaginadoAsync(categoriaId: catId, page: 1, pageSize: 2);
        Assert.Equal(5, pg1.TotalRegistros);
        Assert.Equal(3, pg1.TotalPaginas);
        Assert.Equal(2, pg1.Items.Count);

        var pg3 = await prodRepo.BuscarPaginadoAsync(categoriaId: catId, page: 3, pageSize: 2);
        Assert.Single(pg3.Items);
    }
}
