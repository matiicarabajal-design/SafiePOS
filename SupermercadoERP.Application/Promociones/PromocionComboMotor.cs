namespace SupermercadoERP.Application.Promociones;

public record PromocionComboItemDto(
    long ProductoId,
    string? ProductoDescripcion,
    int CantidadRequerida
);

public record PromocionComboDto(
    long Id,
    string Nombre,
    string Tipo, // MIX_N_X_M | COMBO_FIJO | SEGUNDA_UNIDAD
    int CantidadRequerida,
    int CantidadPaga,
    decimal? PrecioCombo,
    decimal? PorcentajeDescuento,
    long? CategoriaId,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    bool Activo,
    List<PromocionComboItemDto> Items
);

public record CrearPromocionComboItemDto(
    long ProductoId,
    int CantidadRequerida = 1
);

public record CrearPromocionComboDto(
    string Nombre,
    string Tipo,
    int CantidadRequerida,
    int CantidadPaga,
    decimal? PrecioCombo,
    decimal? PorcentajeDescuento,
    long? CategoriaId,
    DateOnly? VigenteDesde,
    DateOnly? VigenteHasta,
    List<CrearPromocionComboItemDto> Items
);

public record CarritoLineaComboInput(
    long ProductoId,
    long? CategoriaId,
    decimal Cantidad,
    decimal PrecioUnitario
);

public record DescuentoComboAplicado(
    long ComboId,
    string Nombre,
    decimal DescuentoTotal,
    Dictionary<long, decimal> DescuentoPorProductoId
);

public record EvaluacionCombosResultado(
    decimal DescuentoTotal,
    Dictionary<long, decimal> DescuentoPorProductoId,
    List<DescuentoComboAplicado> CombosAplicados
);

/// <summary>
/// Motor determinístico compartido (API y Desktop) para evaluar combos precio fijo,
/// Mix &amp; Match NxM combinando distintos productos/sabores y 2da unidad al X%.
/// </summary>
public static class PromocionComboMotor
{
    public static readonly string[] TiposValidos = ["MIX_N_X_M", "COMBO_FIJO", "SEGUNDA_UNIDAD"];

    public static bool EsTipoValido(string? tipo) =>
        !string.IsNullOrWhiteSpace(tipo) &&
        TiposValidos.Contains(tipo.Trim().ToUpperInvariant(), StringComparer.Ordinal);

    public static bool EstaVigente(PromocionComboDto combo, DateOnly hoy)
    {
        if (!combo.Activo) return false;
        if (combo.VigenteDesde.HasValue && hoy < combo.VigenteDesde.Value) return false;
        if (combo.VigenteHasta.HasValue && hoy > combo.VigenteHasta.Value) return false;
        return true;
    }

    public static EvaluacionCombosResultado Evaluar(
        IReadOnlyList<CarritoLineaComboInput> lineas,
        IReadOnlyList<PromocionComboDto> combos,
        DateOnly hoy)
    {
        var descuentosPorProd = new Dictionary<long, decimal>();
        var aplicados = new List<DescuentoComboAplicado>();
        if (lineas.Count == 0 || combos.Count == 0)
            return new EvaluacionCombosResultado(0m, descuentosPorProd, aplicados);

        // Unidades enteras disponibles por producto (agrupadas por producto_id)
        var disponibles = new Dictionary<long, (int Unidades, decimal PrecioUnitario, long? CategoriaId)>();
        foreach (var l in lineas)
        {
            var enteras = (int)Math.Floor(l.Cantidad);
            if (enteras <= 0 || l.PrecioUnitario <= 0m) continue;
            if (disponibles.TryGetValue(l.ProductoId, out var prev))
                disponibles[l.ProductoId] = (prev.Unidades + enteras, l.PrecioUnitario, l.CategoriaId ?? prev.CategoriaId);
            else
                disponibles[l.ProductoId] = (enteras, l.PrecioUnitario, l.CategoriaId);
        }

        var vigentes = combos.Where(c => EstaVigente(c, hoy))
            .OrderBy(c => c.Tipo == "COMBO_FIJO" ? 0 : (c.Tipo == "MIX_N_X_M" ? 1 : 2))
            .ThenBy(c => c.Id)
            .ToList();

        foreach (var combo in vigentes)
        {
            var tipo = combo.Tipo.Trim().ToUpperInvariant();
            if (tipo == "COMBO_FIJO")
                EvaluarComboFijo(combo, disponibles, descuentosPorProd, aplicados);
            else if (tipo == "MIX_N_X_M")
                EvaluarMixNxM(combo, disponibles, descuentosPorProd, aplicados);
            else if (tipo == "SEGUNDA_UNIDAD")
                EvaluarSegundaUnidad(combo, disponibles, descuentosPorProd, aplicados);
        }

        var total = Math.Round(descuentosPorProd.Values.Sum(), 2, MidpointRounding.AwayFromZero);
        return new EvaluacionCombosResultado(total, descuentosPorProd, aplicados);
    }

    private static void EvaluarComboFijo(
        PromocionComboDto combo,
        Dictionary<long, (int Unidades, decimal PrecioUnitario, long? CategoriaId)> disponibles,
        Dictionary<long, decimal> descuentosPorProd,
        List<DescuentoComboAplicado> aplicados)
    {
        if (!combo.PrecioCombo.HasValue || combo.PrecioCombo.Value <= 0m || combo.Items.Count == 0)
            return;

        var veces = int.MaxValue;
        foreach (var req in combo.Items)
        {
            if (req.CantidadRequerida <= 0) return;
            if (!disponibles.TryGetValue(req.ProductoId, out var disp)) return;
            veces = Math.Min(veces, disp.Unidades / req.CantidadRequerida);
        }

        if (veces <= 0 || veces == int.MaxValue) return;

        decimal sumaNormalUnit = 0m;
        foreach (var req in combo.Items)
            sumaNormalUnit += disponibles[req.ProductoId].PrecioUnitario * req.CantidadRequerida;

        var ahorroUnit = sumaNormalUnit - combo.PrecioCombo.Value;
        if (ahorroUnit <= 0m) return;

        var ahorroTotal = Math.Round(ahorroUnit * veces, 2, MidpointRounding.AwayFromZero);
        var mapCombo = new Dictionary<long, decimal>();
        decimal acumulado = 0m;

        for (var i = 0; i < combo.Items.Count; i++)
        {
            var req = combo.Items[i];
            var disp = disponibles[req.ProductoId];
            var parteNormal = disp.PrecioUnitario * req.CantidadRequerida;
            var descItem = i == combo.Items.Count - 1
                ? Math.Round(ahorroTotal - acumulado, 2, MidpointRounding.AwayFromZero)
                : Math.Round(ahorroTotal * (parteNormal / sumaNormalUnit), 2, MidpointRounding.AwayFromZero);

            acumulado += descItem;
            if (descItem > 0m)
            {
                mapCombo[req.ProductoId] = mapCombo.GetValueOrDefault(req.ProductoId) + descItem;
                descuentosPorProd[req.ProductoId] = descuentosPorProd.GetValueOrDefault(req.ProductoId) + descItem;
            }

            disponibles[req.ProductoId] = (disp.Unidades - (req.CantidadRequerida * veces), disp.PrecioUnitario, disp.CategoriaId);
        }

        aplicados.Add(new DescuentoComboAplicado(combo.Id, combo.Nombre, ahorroTotal, mapCombo));
    }

    private static void EvaluarMixNxM(
        PromocionComboDto combo,
        Dictionary<long, (int Unidades, decimal PrecioUnitario, long? CategoriaId)> disponibles,
        Dictionary<long, decimal> descuentosPorProd,
        List<DescuentoComboAplicado> aplicados)
    {
        var n = combo.CantidadRequerida;
        var m = combo.CantidadPaga;
        if (n < 2 || m < 1 || m >= n) return;

        var pool = ExpandirPoolElegible(combo, disponibles);
        var grupos = pool.Count / n;
        if (grupos <= 0) return;

        // Ordenar de menor a mayor precio: en cada grupo de N, las (N-M) más baratas salen gratis
        var gratisTotales = grupos * (n - m);
        var ordenAsc = pool.OrderBy(u => u.Precio).ThenBy(u => u.ProductoId).ToList();
        var mapCombo = new Dictionary<long, decimal>();
        decimal ahorroTotal = 0m;

        for (var i = 0; i < gratisTotales; i++)
        {
            var u = ordenAsc[i];
            var d = Math.Round(u.Precio, 2, MidpointRounding.AwayFromZero);
            ahorroTotal += d;
            mapCombo[u.ProductoId] = mapCombo.GetValueOrDefault(u.ProductoId) + d;
            descuentosPorProd[u.ProductoId] = descuentosPorProd.GetValueOrDefault(u.ProductoId) + d;
        }

        // Consumir las (grupos * n) unidades usadas (las más baratas + las más caras emparejadas)
        var consumidas = grupos * n;
        for (var i = 0; i < consumidas; i++)
        {
            var pid = ordenAsc[i].ProductoId;
            var d = disponibles[pid];
            disponibles[pid] = (d.Unidades - 1, d.PrecioUnitario, d.CategoriaId);
        }

        if (ahorroTotal > 0m)
            aplicados.Add(new DescuentoComboAplicado(combo.Id, combo.Nombre, Math.Round(ahorroTotal, 2, MidpointRounding.AwayFromZero), mapCombo));
    }

    private static void EvaluarSegundaUnidad(
        PromocionComboDto combo,
        Dictionary<long, (int Unidades, decimal PrecioUnitario, long? CategoriaId)> disponibles,
        Dictionary<long, decimal> descuentosPorProd,
        List<DescuentoComboAplicado> aplicados)
    {
        var pct = combo.PorcentajeDescuento ?? 0m;
        if (pct <= 0m || pct > 100m) return;

        var pool = ExpandirPoolElegible(combo, disponibles);
        var pares = pool.Count / 2;
        if (pares <= 0) return;

        // Ordenar de menor a mayor precio: el descuento aplica a las 'pares' unidades más baratas
        var ordenAsc = pool.OrderBy(u => u.Precio).ThenBy(u => u.ProductoId).ToList();
        var mapCombo = new Dictionary<long, decimal>();
        decimal ahorroTotal = 0m;

        for (var i = 0; i < pares; i++)
        {
            var u = ordenAsc[i];
            var d = Math.Round(u.Precio * (pct / 100m), 2, MidpointRounding.AwayFromZero);
            ahorroTotal += d;
            mapCombo[u.ProductoId] = mapCombo.GetValueOrDefault(u.ProductoId) + d;
            descuentosPorProd[u.ProductoId] = descuentosPorProd.GetValueOrDefault(u.ProductoId) + d;
        }

        var consumidas = pares * 2;
        for (var i = 0; i < consumidas; i++)
        {
            var pid = ordenAsc[i].ProductoId;
            var d = disponibles[pid];
            disponibles[pid] = (d.Unidades - 1, d.PrecioUnitario, d.CategoriaId);
        }

        if (ahorroTotal > 0m)
            aplicados.Add(new DescuentoComboAplicado(combo.Id, combo.Nombre, Math.Round(ahorroTotal, 2, MidpointRounding.AwayFromZero), mapCombo));
    }

    private static List<(long ProductoId, decimal Precio)> ExpandirPoolElegible(
        PromocionComboDto combo,
        Dictionary<long, (int Unidades, decimal PrecioUnitario, long? CategoriaId)> disponibles)
    {
        var prodIds = combo.Items.Select(i => i.ProductoId).ToHashSet();
        var pool = new List<(long ProductoId, decimal Precio)>();

        foreach (var (pid, info) in disponibles)
        {
            if (info.Unidades <= 0) continue;
            var coincide = prodIds.Count > 0
                ? prodIds.Contains(pid)
                : (combo.CategoriaId.HasValue && info.CategoriaId.HasValue && combo.CategoriaId.Value == info.CategoriaId.Value);
            if (!coincide) continue;

            for (var k = 0; k < info.Unidades; k++)
                pool.Add((pid, info.PrecioUnitario));
        }

        return pool;
    }
}
