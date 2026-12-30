using SupermercadoERP.Application.Inventario;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Desktop.ViewModels;
using Xunit;

namespace SupermercadoERP.Tests;

public class Bloques2y3Tests
{
    [Fact]
    public void FefoAllocator_ConsumePrimeroLotesProximosAVencerYDistribuyeExcedente()
    {
        var lotes = new[]
        {
            new LoteDisponibleFefo(10, new DateOnly(2027, 3, 1), 10m),
            new LoteDisponibleFefo(11, new DateOnly(2027, 1, 15), 4m),
            new LoteDisponibleFefo(12, new DateOnly(2027, 2, 1), 0m),  // vacío: se ignora
            new LoteDisponibleFefo(13, new DateOnly(2027, 2, 10), 5m),
        };

        var consumos = FefoAllocator.DistribuirConsumo(lotes, cantidadVendida: 7m);

        Assert.Equal(2, consumos.Count);
        Assert.Equal(11L, consumos[0].LoteId);
        Assert.Equal(4m, consumos[0].CantidadConsumida);
        Assert.Equal(13L, consumos[1].LoteId);
        Assert.Equal(3m, consumos[1].CantidadConsumida);
    }

    [Fact]
    public void FefoAllocator_NoExcedeDisponibleCuandoVentaSuperaLotes()
    {
        var lotes = new[]
        {
            new LoteDisponibleFefo(1, new DateOnly(2027, 1, 1), 2m),
            new LoteDisponibleFefo(2, new DateOnly(2027, 1, 1), 3m),
        };

        var consumos = FefoAllocator.DistribuirConsumo(lotes, cantidadVendida: 10m);

        Assert.Equal(2, consumos.Count);
        Assert.Equal(5m, consumos.Sum(c => c.CantidadConsumida));
    }

    [Theory]
    [InlineData("ST,GS,+001.250kg", "1.250")]
    [InlineData("001.485", "1.485")]
    [InlineData("W:0,750kg", "0.750")]
    [InlineData("1250g", "1.250")]
    [InlineData("P:02.500", "2.500")]
    public void BalanzaSerialService_ParsearTramaPeso_InterpretaProtocolosComerciales(string trama, string esperadoStr)
    {
        var esperado = decimal.Parse(esperadoStr, System.Globalization.CultureInfo.InvariantCulture);
        var peso = BalanzaSerialService.ParsearTramaPeso(trama);
        Assert.NotNull(peso);
        Assert.Equal(esperado, peso!.Value);
    }

    [Theory]
    [InlineData("US,GS,+001.250kg")] // inestable
    [InlineData("000.000")]
    [InlineData("-0.500kg")]
    [InlineData("")]
    [InlineData("ERR")]
    public void BalanzaSerialService_ParsearTramaPeso_RechazaTramasInestablesOInvalidas(string trama)
    {
        Assert.Null(BalanzaSerialService.ParsearTramaPeso(trama));
    }

    [Fact]
    public void CustomerDisplayViewModel_SincronizaCarritoYMensajePostVenta()
    {
        var vm = new CustomerDisplayViewModel();
        var carrito = new List<CartItemViewModel>
        {
            new() { ProductoId = 1, Descripcion = "Fideos 500g", PrecioUnitario = 1500m, Cantidad = 2m },
            new() { ProductoId = 2, Descripcion = "Queso rallado", PrecioUnitario = 2200m, Cantidad = 1m }
        };

        vm.ActualizarDesdeCarrito("Supermercado Demo", carrito, subtotal: 5200m, descuento: 200m, total: 5000m);

        Assert.True(vm.HayItems);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("Queso rallado", vm.UltimoProductoNombre);
        Assert.Equal(5000m, vm.Total);

        vm.MostrarGraciasPorCompra(5000m, vuelto: 1000m);
        Assert.False(vm.HayItems);
        Assert.Contains("1.000", vm.UltimoProductoDetalle);
    }
}
