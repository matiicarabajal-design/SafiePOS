using Npgsql;
using SupermercadoERP.Application.Clientes;
using SupermercadoERP.Application.Ventas;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;

namespace SupermercadoERP.Tests;

public class FaseCImputacionCtaCtePostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public FaseCImputacionCtaCtePostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    [Fact]
    public async Task CuentaCorriente_ImputacionFifoYExplicitaPorComprobanteConValidacionServidor()
    {
        var ventaRepo = new VentaRepository(_db.ConnectionString);
        var cliRepo = new ClienteRepository(_db.ConnectionString);

        long userId, catId, prodId, cajaId, clienteId;
        await using (var conn = new NpgsqlConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.usuarios (username, password_hash, rol_id, activo, debe_cambiar_password)
                VALUES (@u, 'hash', (SELECT id FROM public.roles WHERE nombre = 'ADMIN' LIMIT 1), TRUE, FALSE) RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("u", $"usr_imp_{Guid.NewGuid():N}"[..16]);
                userId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand("INSERT INTO public.categorias (nombre) VALUES (@n) RETURNING id;", conn))
            {
                cmd.Parameters.AddWithValue("n", $"CatImp_{Guid.NewGuid():N}"[..16]);
                catId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO public.productos (categoria_id, codigo_interno, codigo_barras, descripcion, precio_venta, precio_costo, unidad_medida, activo)
                VALUES (@cat, @c, @c, 'Prod Imputacion CC', 1000, 600, 'UN', TRUE) RETURNING id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("cat", catId);
                cmd.Parameters.AddWithValue("c", $"IMP_{Guid.NewGuid():N}"[..16]);
                prodId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.stock (sucursal_id, producto_id, cantidad) VALUES (1, @p, 50) ON CONFLICT (sucursal_id, producto_id) DO UPDATE SET cantidad = 50;", conn))
            {
                cmd.Parameters.AddWithValue("p", prodId);
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.cajas (sucursal_id, numero_caja, usuario_id, monto_inicial, estado) VALUES (1, 88, @u, 0, 'ABIERTA') RETURNING id;", conn))
            {
                cmd.Parameters.AddWithValue("u", userId);
                cajaId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
        }

        clienteId = await cliRepo.CrearAsync(new CrearClienteDto("Empresa Imputacion SA", "30112233449", null, null, null, 50000m));

        // 2 ventas fiadas: Venta A ($3000) y Venta B ($2000) -> deuda total $5000
        var v1 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, userId, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 3m, 1000m, 600m, 21m, 0m)],
            [new RegistrarVentaPagoDto(6, 3000m, null)], clienteId));
        var v2 = await ventaRepo.RegistrarVentaAsync(new RegistrarVentaDto(
            1, cajaId, userId, Guid.NewGuid(), 0m,
            [new RegistrarVentaItemDto(prodId, 2m, 1000m, 600m, 21m, 0m)],
            [new RegistrarVentaPagoDto(6, 2000m, null)], clienteId));

        var pendientes0 = await cliRepo.ObtenerComprobantesPendientesAsync(clienteId);
        Assert.Equal(2, pendientes0.Count);
        Assert.Equal(v1.Id, pendientes0[0].VentaId);
        Assert.Equal(3000m, pendientes0[0].SaldoPendiente);
        Assert.Equal(v2.Id, pendientes0[1].VentaId);
        Assert.Equal(2000m, pendientes0[1].SaldoPendiente);

        // 1. Pago explícito imputando $1500 directamente a la Venta B (la más nueva)
        await cliRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
            clienteId, userId, 1500m, 1, cajaId, "Pago específico factura B",
            [new ImputacionPagoItemDto(v2.Id, 1500m)]));

        var pendientes1 = await cliRepo.ObtenerComprobantesPendientesAsync(clienteId);
        Assert.Equal(3000m, Assert.Single(pendientes1, p => p.VentaId == v1.Id).SaldoPendiente);
        var pB = Assert.Single(pendientes1, p => p.VentaId == v2.Id);
        Assert.Equal(500m, pB.SaldoPendiente);
        Assert.Equal("PARCIAL", pB.EstadoPago);

        // 2. El servidor rechaza imputar más del saldo pendiente de la Venta B ($600 > $500)
        await Assert.ThrowsAsync<InvalidOperationException>(() => cliRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
            clienteId, userId, 600m, 1, cajaId, "Sobreimputación",
            [new ImputacionPagoItemDto(v2.Id, 600m)])));

        // 3. Pago por defecto (sin imputaciones) -> aplica FIFO automático ($3200 cancela Venta A $3000 y $200 de Venta B)
        await cliRepo.RegistrarPagoAsync(new RegistrarPagoClienteDto(
            clienteId, userId, 3200m, 1, cajaId, "Entrega general FIFO"));

        var pendientes2 = await cliRepo.ObtenerComprobantesPendientesAsync(clienteId);
        var unica = Assert.Single(pendientes2);
        Assert.Equal(v2.Id, unica.VentaId);
        Assert.Equal(300m, unica.SaldoPendiente);

        // Cerrar caja de prueba para no interferir con otros tests
        await using var conn2 = new NpgsqlConnection(_db.ConnectionString);
        await conn2.OpenAsync();
        await using var cmdC = new NpgsqlCommand("UPDATE public.cajas SET estado = 'CERRADA' WHERE id = @id;", conn2);
        cmdC.Parameters.AddWithValue("id", cajaId);
        await cmdC.ExecuteNonQueryAsync();
    }
}
