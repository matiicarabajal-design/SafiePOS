using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SupermercadoERP.Application.Promociones;
using SupermercadoERP.Desktop.Services;

namespace SupermercadoERP.Desktop.ViewModels;

public record ComboItemDraft(long ProductoId, string Descripcion, int CantidadRequerida)
{
    public string Etiqueta => CantidadRequerida > 1 ? $"{CantidadRequerida}x {Descripcion}" : Descripcion;
}

public partial class MainWindowViewModel
{
    public ObservableCollection<PromocionComboDesktopDto> CombosActivos { get; } = new();
    public ObservableCollection<ComboItemDraft> ComboItemsDraft { get; } = new();
    public ObservableCollection<string> TiposCombo { get; } = new() { "MIX_N_X_M", "COMBO_FIJO", "SEGUNDA_UNIDAD" };

    [ObservableProperty] private string _comboNombreTexto = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EsComboMixNxM))]
    [NotifyPropertyChangedFor(nameof(EsComboFijo))]
    [NotifyPropertyChangedFor(nameof(EsComboSegundaUnidad))]
    private string _comboTipoSeleccionado = "MIX_N_X_M";

    public bool EsComboMixNxM => ComboTipoSeleccionado == "MIX_N_X_M";
    public bool EsComboFijo => ComboTipoSeleccionado == "COMBO_FIJO";
    public bool EsComboSegundaUnidad => ComboTipoSeleccionado == "SEGUNDA_UNIDAD";

    [ObservableProperty] private string _comboLlevaNTexto = "3";
    [ObservableProperty] private string _comboPagaMTexto = "2";
    [ObservableProperty] private string _comboPrecioFijoTexto = string.Empty;
    [ObservableProperty] private string _comboPorcentajeSegundaTexto = "50";
    [ObservableProperty] private CategoriaDto? _comboCategoriaSeleccionada;
    [ObservableProperty] private ProductoDto? _comboProductoAgregarSeleccionado;
    [ObservableProperty] private string _comboProductoCantidadTexto = "1";
    [ObservableProperty] private string _mensajeCombos = string.Empty;

    // Aviso en vivo en POS cuando se dispara un combo / Mix & Match
    [ObservableProperty] private string _resumenCombosPosTexto = string.Empty;
    public bool HayCombosAplicadosEnPos => !string.IsNullOrWhiteSpace(ResumenCombosPosTexto);

    partial void OnResumenCombosPosTextoChanged(string value) => OnPropertyChanged(nameof(HayCombosAplicadosEnPos));

    [RelayCommand]
    private async Task CargarCombosAsync()
    {
        var lista = await _api.ObtenerCombosAsync();
        CombosActivos.Clear();
        foreach (var c in lista)
            CombosActivos.Add(c);

        ComboProductoAgregarSeleccionado ??= Productos.FirstOrDefault();
    }

    [RelayCommand]
    private void AgregarItemADraftCombo()
    {
        if (ComboProductoAgregarSeleccionado is null) return;
        if (!int.TryParse(ComboProductoCantidadTexto.Trim(), out var cant) || cant < 1)
            cant = 1;

        var existente = ComboItemsDraft.FirstOrDefault(x => x.ProductoId == ComboProductoAgregarSeleccionado.Id);
        if (existente is not null)
            ComboItemsDraft.Remove(existente);

        ComboItemsDraft.Add(new ComboItemDraft(
            ComboProductoAgregarSeleccionado.Id,
            ComboProductoAgregarSeleccionado.Descripcion,
            cant));
        ComboProductoCantidadTexto = "1";
    }

    [RelayCommand]
    private void QuitarItemDeDraftCombo(ComboItemDraft? item)
    {
        if (item is not null)
            ComboItemsDraft.Remove(item);
    }

    [RelayCommand]
    private async Task CrearComboAsync()
    {
        MensajeCombos = string.Empty;
        if (string.IsNullOrWhiteSpace(ComboNombreTexto))
        {
            MensajeCombos = "Ingresá un nombre para el combo o promoción cruzada.";
            return;
        }

        int cantReq = 2, cantPaga = 1;
        decimal? precioCombo = null;
        decimal? pctSegunda = null;

        if (EsComboMixNxM)
        {
            if (!int.TryParse(ComboLlevaNTexto, out cantReq) || !int.TryParse(ComboPagaMTexto, out cantPaga) || cantReq < 2 || cantPaga < 1 || cantPaga >= cantReq)
            {
                MensajeCombos = "Indicá valores válidos para Mix NxM (ej. Lleva 3, Paga 2).";
                return;
            }
        }
        else if (EsComboFijo)
        {
            if (!TryParseDecimal(ComboPrecioFijoTexto, out var p) || p <= 0m)
            {
                MensajeCombos = "Ingresá un precio fijo de combo mayor a 0.";
                return;
            }
            if (ComboItemsDraft.Count < 2)
            {
                MensajeCombos = "Agregá al menos 2 productos al combo precio fijo.";
                return;
            }
            precioCombo = p;
        }
        else if (EsComboSegundaUnidad)
        {
            if (!TryParseDecimal(ComboPorcentajeSegundaTexto, out var pct) || pct <= 0m || pct > 100m)
            {
                MensajeCombos = "Ingresá un porcentaje válido (1 a 100) para la 2da unidad.";
                return;
            }
            pctSegunda = pct;
        }

        var itemsReq = ComboItemsDraft
            .Select(i => new CrearPromocionComboItemRequest(i.ProductoId, i.CantidadRequerida))
            .ToList();

        var catId = (!EsComboFijo && itemsReq.Count == 0) ? ComboCategoriaSeleccionada?.Id : null;
        if (!EsComboFijo && itemsReq.Count == 0 && !catId.HasValue)
        {
            MensajeCombos = "Elegí una categoría o agregá productos combinables.";
            return;
        }

        var req = new CrearPromocionComboRequest(
            Nombre: ComboNombreTexto.Trim(),
            Tipo: ComboTipoSeleccionado,
            CantidadRequerida: cantReq,
            CantidadPaga: cantPaga,
            PrecioCombo: precioCombo,
            PorcentajeDescuento: pctSegunda,
            CategoriaId: catId,
            VigenteDesde: null,
            VigenteHasta: null,
            Items: itemsReq);

        var (ok, error) = await _api.CrearComboAsync(req);
        if (!ok)
        {
            MensajeCombos = error ?? "No se pudo crear el combo.";
            return;
        }

        ComboNombreTexto = string.Empty;
        ComboPrecioFijoTexto = string.Empty;
        ComboItemsDraft.Clear();
        MensajeCombos = "Combo / promo cruzada creada correctamente.";
        await CargarCombosAsync();
        RecalcularTotal();
    }

    [RelayCommand]
    private async Task DesactivarComboAsync(PromocionComboDesktopDto? combo)
    {
        if (combo is null) return;
        var (ok, error) = await _api.DesactivarComboAsync(combo.Id);
        MensajeCombos = ok ? $"'{combo.Nombre}' desactivado." : (error ?? "No se pudo desactivar.");
        if (ok)
        {
            await CargarCombosAsync();
            RecalcularTotal();
        }
    }

    private void AplicarCombosCruzadosAlCarrito()
    {
        if (CombosActivos.Count == 0 || Carrito.Count == 0)
        {
            ResumenCombosPosTexto = string.Empty;
            return;
        }

        var lineas = Carrito.Select(it => new CarritoLineaComboInput(
            it.ProductoId,
            Productos.FirstOrDefault(p => p.Id == it.ProductoId)?.CategoriaId,
            it.Cantidad,
            it.PrecioUnitario)).ToList();

        var combosApp = CombosActivos.Select(c => new PromocionComboDto(
            c.Id, c.Nombre, c.Tipo, c.CantidadRequerida, c.CantidadPaga,
            c.PrecioCombo, c.PorcentajeDescuento, c.CategoriaId,
            c.VigenteDesde, c.VigenteHasta, c.Activo,
            c.Items.Select(i => new PromocionComboItemDto(i.ProductoId, i.ProductoDescripcion, i.CantidadRequerida)).ToList()
        )).ToList();

        var eval = PromocionComboMotor.Evaluar(lineas, combosApp, DateOnly.FromDateTime(DateTime.Today));
        if (eval.CombosAplicados.Count == 0)
        {
            ResumenCombosPosTexto = string.Empty;
            return;
        }

        foreach (var (prodId, descCombo) in eval.DescuentoPorProductoId)
        {
            var linea = Carrito.FirstOrDefault(c => c.ProductoId == prodId);
            if (linea is not null && descCombo > linea.Descuento)
            {
                linea.DescuentoTexto = descCombo.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        var nombres = string.Join(" · ", eval.CombosAplicados.Select(x => $"{x.Nombre} (-${x.DescuentoTotal:N2})"));
        ResumenCombosPosTexto = $"Combos aplicados: {nombres}";
    }
}
