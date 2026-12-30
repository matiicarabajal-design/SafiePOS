using System;
using System.Collections.Generic;

namespace SupermercadoERP.Desktop.Services;

/// <summary>
/// Lógica pura de cálculos del Punto de Venta (totales, descuentos, promociones,
/// listas de precios, vuelto y contador de billetes). Independiente de la UI para
/// facilitar pruebas unitarias determinísticas.
/// </summary>
public static class PosCalculationService
{
    public static decimal CalcularPrecioConLista(decimal precioBase, decimal ajustePorcentaje)
    {
        if (ajustePorcentaje == 0m) return Math.Max(0m, precioBase);
        var calculado = Math.Round(precioBase * (1m + (ajustePorcentaje / 100m)), 2, MidpointRounding.AwayFromZero);
        return calculado < 0m ? 0m : calculado;
    }

    public static decimal CalcularDescuentoGeneral(decimal subtotal, decimal valorDescuento, bool esPorcentaje)
    {
        if (subtotal <= 0m || valorDescuento <= 0m)
            return 0m;

        var desc = esPorcentaje
            ? Math.Round(subtotal * (valorDescuento / 100m), 2, MidpointRounding.AwayFromZero)
            : valorDescuento;

        return Math.Min(subtotal, Math.Max(0m, desc));
    }

    public static decimal CalcularVuelto(decimal montoRecibido, decimal totalVenta)
    {
        if (montoRecibido <= totalVenta)
            return 0m;
        return Math.Round(montoRecibido - totalVenta, 2, MidpointRounding.AwayFromZero);
    }

    public static (bool Valido, decimal Vuelto, string? Error) ValidarPagos(
        decimal totalVenta,
        IEnumerable<(bool EsEfectivo, decimal Monto)> pagos)
    {
        decimal totalNoEfectivo = 0m;
        decimal totalEfectivo = 0m;
        int cantidad = 0;

        foreach (var (esEfectivo, montoRaw) in pagos)
        {
            var monto = Math.Round(montoRaw, 2, MidpointRounding.AwayFromZero);
            if (monto <= 0m)
                return (false, 0m, "Todos los pagos deben tener un monto mayor a cero.");

            cantidad++;
            if (esEfectivo) totalEfectivo += monto;
            else totalNoEfectivo += monto;
        }

        if (cantidad == 0)
            return (false, 0m, "Ingresá al menos un medio de pago.");

        if (totalNoEfectivo > totalVenta)
            return (false, 0m,
                $"Los pagos que no son en efectivo (${totalNoEfectivo:N2}) no pueden superar el total de la venta (${totalVenta:N2}).");

        if (totalEfectivo > 0m && totalNoEfectivo >= totalVenta)
            return (false, 0m,
                "El total ya está cubierto por medios que no son en efectivo; no corresponde agregar efectivo.");

        var totalRecibido = totalNoEfectivo + totalEfectivo;
        if (totalRecibido < totalVenta)
            return (false, 0m, $"Faltan ${(totalVenta - totalRecibido):N2} por cubrir.");

        var vuelto = Math.Round(totalRecibido - totalVenta, 2, MidpointRounding.AwayFromZero);
        return (true, vuelto, null);
    }

    public static decimal CalcularDescuentoPromocion(
        string tipo,
        decimal cantidad,
        decimal precioUnitario,
        decimal cantidadMinima,
        int? llevaN,
        int? pagaM,
        decimal descuentoPorcentaje)
    {
        if (cantidad <= 0m || precioUnitario <= 0m)
            return 0m;

        if (tipo == "NXM" && llevaN is > 1 && pagaM is >= 1 && pagaM < llevaN)
        {
            var grupos = Math.Floor(cantidad / llevaN.Value);
            if (grupos <= 0m) return 0m;
            var gratis = grupos * (llevaN.Value - pagaM.Value);
            return Math.Round(gratis * precioUnitario, 2, MidpointRounding.AwayFromZero);
        }

        if (tipo == "PORCENTAJE_VOLUMEN" && cantidad >= cantidadMinima && descuentoPorcentaje > 0m)
        {
            var bruto = cantidad * precioUnitario;
            return Math.Round(bruto * (descuentoPorcentaje / 100m), 2, MidpointRounding.AwayFromZero);
        }

        return 0m;
    }

    public static bool EstaPromocionVigente(bool activa, DateOnly? desde, DateOnly? hasta, DateOnly fecha)
    {
        if (!activa) return false;
        if (desde.HasValue && desde.Value > fecha) return false;
        if (hasta.HasValue && hasta.Value < fecha) return false;
        return true;
    }

    public static decimal CalcularTotalBilletes(
        int b20000, int b10000, int b2000, int b1000, int b500, int b200, int b100, decimal monedasOtros)
    {
        var total =
            Math.Max(0, b20000) * 20000m +
            Math.Max(0, b10000) * 10000m +
            Math.Max(0, b2000) * 2000m +
            Math.Max(0, b1000) * 1000m +
            Math.Max(0, b500) * 500m +
            Math.Max(0, b200) * 200m +
            Math.Max(0, b100) * 100m +
            Math.Max(0m, monedasOtros);

        return Math.Round(total, 2, MidpointRounding.AwayFromZero);
    }

    public static bool SuperaTopeDescuentoCajero(
        decimal subtotal,
        decimal descuentoGeneral,
        IEnumerable<(decimal ImporteBruto, decimal Descuento)> items,
        decimal topePorcentaje = 10m)
    {
        var pctGeneral = subtotal > 0m ? (descuentoGeneral / subtotal) * 100m : 0m;
        if (pctGeneral > topePorcentaje) return true;

        foreach (var (bruto, desc) in items)
        {
            if (bruto > 0m && (desc / bruto) * 100m > topePorcentaje)
                return true;
        }

        return false;
    }
}
