using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SupermercadoERP.Desktop.Services;

public record PosItemPersistido(
    long ProductoId,
    string Descripcion,
    decimal PrecioUnitario,
    decimal CostoUnitario,
    decimal IvaPorcentaje,
    decimal Cantidad,
    string DescuentoTexto
);

public record PagoPosPersistido(
    short MedioPagoId,
    string MedioPagoNombre,
    decimal Monto,
    long? TarjetaId,
    string? TarjetaNombre
);

public record TicketEnEsperaPersistido(
    int Numero,
    DateTime CreadoEn,
    List<PosItemPersistido> Items,
    string DescuentoTexto,
    string TipoDescuento,
    decimal TotalEstimado,
    long? ClienteId
);

public record PosEstadoPersistido(
    int UltimoNumeroTicketEspera,
    List<PosItemPersistido> CarritoActivo,
    string DescuentoTexto,
    string TipoDescuento,
    long? ClienteId,
    List<TicketEnEsperaPersistido> TicketsEnEspera,
    Guid? VentaIdempotencyKey = null,
    bool CobroPendienteReintento = false,
    List<PagoPosPersistido>? PagosCombinados = null,
    string MontoRecibidoTexto = "",
    short? MedioPagoId = null,
    long? TarjetaId = null,
    long? ListaPrecioId = null
);

/// <summary>
/// Persiste en disco de forma atómica el carrito activo, la clave de idempotencia del cobro
/// en curso, pagos combinados y tickets en espera del POS para evitar pérdida o duplicación
/// de ventas ante cortes de red, cortes de luz o reinicios inesperados.
/// </summary>
public static class PosStatePersistenceService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string RutaPorDefecto => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SupermercadoERP",
        "pos-state.json");

    public static void Guardar(PosEstadoPersistido estado, string? rutaPersonalizada = null)
    {
        var ruta = rutaPersonalizada ?? RutaPorDefecto;
        try
        {
            var dir = Path.GetDirectoryName(ruta);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = ruta + ".tmp";
            var json = JsonSerializer.Serialize(estado, JsonOpts);
            File.WriteAllText(tmp, json);
            File.Move(tmp, ruta, overwrite: true);
        }
        catch
        {
            // No bloquear la operación de caja si el disco está lleno o protegido
        }
    }

    public static PosEstadoPersistido? Cargar(string? rutaPersonalizada = null)
    {
        var ruta = rutaPersonalizada ?? RutaPorDefecto;
        try
        {
            if (!File.Exists(ruta))
                return null;

            var json = File.ReadAllText(ruta);
            return JsonSerializer.Deserialize<PosEstadoPersistido>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public static void Limpiar(string? rutaPersonalizada = null)
    {
        var ruta = rutaPersonalizada ?? RutaPorDefecto;
        try
        {
            if (File.Exists(ruta))
                File.Delete(ruta);
        }
        catch { }
    }
}
