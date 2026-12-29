using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private bool _aplicandoPromociones;

    public ObservableCollection<PromocionDto> PromocionesActivas { get; } = new();
    public ObservableCollection<string> TiposPromocion { get; } = new() { "NXM", "PORCENTAJE_VOLUMEN" };
    public ObservableCollection<string> AlcancesPromocion { get; } = new() { "PRODUCTO", "CATEGORIA" };

    [ObservableProperty]
    private string _promoNombreTexto = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EsPromoNxm))]
    [NotifyPropertyChangedFor(nameof(EsPromoPorcentaje))]
    private string _promoTipoSeleccionado = "NXM";

    public bool EsPromoNxm => PromoTipoSeleccionado == "NXM";
    public bool EsPromoPorcentaje => PromoTipoSeleccionado == "PORCENTAJE_VOLUMEN";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EsPromoPorProducto))]
    [NotifyPropertyChangedFor(nameof(EsPromoPorCategoria))]
    private string _promoAlcanceSeleccionado = "PRODUCTO";

    public bool EsPromoPorProducto => PromoAlcanceSeleccionado == "PRODUCTO";
    public bool EsPromoPorCategoria => PromoAlcanceSeleccionado == "CATEGORIA";

    [ObservableProperty]
    private ProductoDto? _promoProductoSeleccionado;

    [ObservableProperty]
    private CategoriaDto? _promoCategoriaSeleccionada;

    [ObservableProperty]
    private string _promoLlevaNTexto = "2";

    [ObservableProperty]
    private string _promoPagaMTexto = "1";

    [ObservableProperty]
    private string _promoCantidadMinimaTexto = "3";

    [ObservableProperty]
    private string _promoDescuentoPorcentajeTexto = "15";

    [ObservableProperty]
    private string _promoVigenteDesdeTexto = string.Empty;

    [ObservableProperty]
    private string _promoVigenteHastaTexto = string.Empty;

    [ObservableProperty]
    private string _mensajePromociones = string.Empty;

    [RelayCommand]
    private async Task CargarPromocionesAsync()
    {
        var lista = await _api.ObtenerPromocionesAsync();
        PromocionesActivas.Clear();
        foreach (var p in lista)
            PromocionesActivas.Add(p);

        PromoProductoSeleccionado ??= Productos.FirstOrDefault();
        PromoCategoriaSeleccionada ??= Categorias.FirstOrDefault();
    }

    [RelayCommand]
    private async Task CrearPromocionAsync()
    {
        MensajePromociones = string.Empty;
        if (string.IsNullOrWhiteSpace(PromoNombreTexto))
        {
            MensajePromociones = "Ingresá un nombre para la promoción.";
            return;
        }

        long? prodId = null;
        long? catId = null;
        if (PromoAlcanceSeleccionado == "PRODUCTO")
        {
            if (PromoProductoSeleccionado is null)
            {
                MensajePromociones = "Seleccioná un producto.";
                return;
            }
            prodId = PromoProductoSeleccionado.Id;
        }
        else
        {
            if (PromoCategoriaSeleccionada is null)
            {
                MensajePromociones = "Seleccioná una categoría.";
                return;
            }
            catId = PromoCategoriaSeleccionada.Id;
        }

        int? llevaN = null;
        int? pagaM = null;
        decimal cantMin = 2m;
        decimal descPct = 0m;

        if (PromoTipoSeleccionado == "NXM")
        {
            if (!int.TryParse(PromoLlevaNTexto, out var ln) || !int.TryParse(PromoPagaMTexto, out var pm) || ln < 2 || pm < 1 || pm >= ln)
            {
                MensajePromociones = "En NxM ingresá valores válidos (ej. Lleva 2, Paga 1).";
                return;
            }
            llevaN = ln;
            pagaM = pm;
            cantMin = ln;
        }
        else
        {
            if (!TryParseDecimal(PromoCantidadMinimaTexto, out cantMin) || cantMin <= 0)
            {
                MensajePromociones = "Ingresá una cantidad mínima mayor a 0.";
                return;
            }
            if (!TryParseDecimal(PromoDescuentoPorcentajeTexto, out descPct) || descPct <= 0 || descPct > 100)
            {
                MensajePromociones = "Ingresá un porcentaje de descuento entre 1 y 100.";
                return;
            }
        }

        DateOnly? desde = null;
        DateOnly? hasta = null;
        if (!string.IsNullOrWhiteSpace(PromoVigenteDesdeTexto))
        {
            if (!DateOnly.TryParseExact(PromoVigenteDesdeTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                MensajePromociones = "Fecha 'Desde' inválida (usá AAAA-MM-DD).";
                return;
            }
            desde = d;
        }
        if (!string.IsNullOrWhiteSpace(PromoVigenteHastaTexto))
        {
            if (!DateOnly.TryParseExact(PromoVigenteHastaTexto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var h))
            {
                MensajePromociones = "Fecha 'Hasta' inválida (usá AAAA-MM-DD).";
                return;
            }
            hasta = h;
        }

        var req = new CrearPromocionRequest(
            Nombre: PromoNombreTexto.Trim(),
            Tipo: PromoTipoSeleccionado,
            ProductoId: prodId,
            CategoriaId: catId,
            CantidadMinima: cantMin,
            LlevaN: llevaN,
            PagaM: pagaM,
            DescuentoPorcentaje: descPct,
            VigenteDesde: desde,
            VigenteHasta: hasta
        );

        var (ok, error) = await _api.CrearPromocionAsync(req);
        if (!ok)
        {
            MensajePromociones = $"Error al crear promoción: {error}";
            return;
        }

        PromoNombreTexto = string.Empty;
        MensajePromociones = "Promoción creada correctamente.";
        await CargarPromocionesAsync();
        RecalcularTotal();
    }

    [RelayCommand]
    private async Task DesactivarPromocionAsync(PromocionDto? promo)
    {
        if (promo is null) return;
        var (ok, error) = await _api.DesactivarPromocionAsync(promo.Id);
        if (!ok)
        {
            MensajePromociones = $"No se pudo desactivar: {error}";
            return;
        }

        MensajePromociones = $"Promoción '{promo.Nombre}' desactivada.";
        await CargarPromocionesAsync();
        RecalcularTotal();
    }

    private void AplicarPromocionesAlCarrito()
    {
        if (_aplicandoPromociones || PromocionesActivas.Count == 0 || Carrito.Count == 0)
            return;

        _aplicandoPromociones = true;
        try
        {
            var hoy = DateOnly.FromDateTime(DateTime.Today);
            var vigentes = PromocionesActivas.Where(p =>
                p.Activa &&
                (!p.VigenteDesde.HasValue || p.VigenteDesde.Value <= hoy) &&
                (!p.VigenteHasta.HasValue || p.VigenteHasta.Value >= hoy)).ToList();

            if (vigentes.Count == 0) return;

            foreach (var item in Carrito)
            {
                var catId = Productos.FirstOrDefault(p => p.Id == item.ProductoId)?.CategoriaId;
                decimal mejorDescuento = 0m;

                foreach (var promo in vigentes)
                {
                    var coincide = (promo.ProductoId.HasValue && promo.ProductoId.Value == item.ProductoId)
                        || (promo.CategoriaId.HasValue && catId.HasValue && promo.CategoriaId.Value == catId.Value);

                    if (!coincide) continue;

                    decimal desc = 0m;
                    if (promo.Tipo == "NXM" && promo.LlevaN is > 1 && promo.PagaM is >= 1 && promo.PagaM < promo.LlevaN)
                    {
                        var grupos = Math.Floor(item.Cantidad / promo.LlevaN.Value);
                        if (grupos > 0)
                        {
                            var gratis = grupos * (promo.LlevaN.Value - promo.PagaM.Value);
                            desc = Math.Round(gratis * item.PrecioUnitario, 2);
                        }
                    }
                    else if (promo.Tipo == "PORCENTAJE_VOLUMEN" && item.Cantidad >= promo.CantidadMinima && promo.DescuentoPorcentaje > 0)
                    {
                        desc = Math.Round(item.ImporteBruto * (promo.DescuentoPorcentaje / 100m), 2);
                    }

                    if (desc > mejorDescuento)
                        mejorDescuento = desc;
                }

                if (mejorDescuento > 0m && mejorDescuento > item.Descuento)
                {
                    item.DescuentoTexto = mejorDescuento.ToString("0.00", CultureInfo.InvariantCulture);
                }
            }
        }
        finally
        {
            _aplicandoPromociones = false;
        }
    }
}
