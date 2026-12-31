namespace SupermercadoERP.Application.Cajas;

public record MonitorCajaThresholds(
    int ActivaSegundos = 30,
    int ParadaMinutos = 3,
    int OfflineSegundos = 45,
    decimal TopeEfectivoAlerta = 0m
)
{
    public MonitorCajaThresholds Normalizar() => new(
        ActivaSegundos: Math.Clamp(ActivaSegundos, 10, 300),
        ParadaMinutos: Math.Clamp(ParadaMinutos, 1, 60),
        OfflineSegundos: Math.Clamp(OfflineSegundos, 15, 300),
        TopeEfectivoAlerta: Math.Max(0m, TopeEfectivoAlerta)
    );
}

public record HeartbeatTerminalRequestDto(
    long SucursalId,
    short NumeroCaja,
    string Nombre,
    long? CajaId,
    bool EnVistaPos,
    int ItemsEnCarrito,
    int VentasOfflinePendientes,
    bool HuboActividadReciente
);

public record EstadoCajaMonitorDto(
    long SucursalId,
    short NumeroCaja,
    string Nombre,
    string EstadoMonitor, // ACTIVA | LIBRE | PARADA | SIN_CONEXION | CERRADA
    long? CajaAbiertaId,
    DateTimeOffset? CajaAbiertaEn,
    string? UsuarioActual,
    string? UsuarioRol,
    int ItemsEnCarrito,
    int TicketsTurno,
    int VentasOfflinePendientes,
    DateTimeOffset? UltimoHeartbeatEn,
    DateTimeOffset? UltimaActividadEn,
    DateTimeOffset? UltimaVentaEn,
    int SegundosSinHeartbeat,
    int SegundosSinActividad,
    string? IpOrigen,
    string DetalleEstado,
    decimal EfectivoActual = 0m,
    bool AlertaRetiroEfectivo = false,
    decimal TopeEfectivoConfigurado = 0m
);

/// <summary>
/// Evaluador determinístico en servidor de los 5 estados de una caja/terminal
/// usando siempre el reloj del servidor (PostgreSQL NOW()).
/// </summary>
public static class MonitorCajaEvaluador
{
    public static (string Estado, string Detalle, int SegSinHeartbeat, int SegSinActividad) EvaluarEstado(
        DateTimeOffset ahoraServidor,
        long? cajaAbiertaId,
        DateTimeOffset? cajaAbiertaEn,
        DateTimeOffset? ultimoHeartbeatEn,
        DateTimeOffset? ultimaActividadEn,
        DateTimeOffset? ultimaVentaEn,
        int itemsEnCarrito,
        int ventasOfflinePendientes,
        MonitorCajaThresholds umbrales)
    {
        var u = umbrales.Normalizar();

        var segHb = ultimoHeartbeatEn.HasValue
            ? Math.Max(0, (int)Math.Floor((ahoraServidor - ultimoHeartbeatEn.Value).TotalSeconds))
            : int.MaxValue;

        var actividadEfectiva = MaxFecha(ultimaActividadEn, ultimaVentaEn, cajaAbiertaEn);
        var segAct = actividadEfectiva.HasValue
            ? Math.Max(0, (int)Math.Floor((ahoraServidor - actividadEfectiva.Value).TotalSeconds))
            : int.MaxValue;

        // 1. Sin señal del terminal
        if (!ultimoHeartbeatEn.HasValue || segHb > u.OfflineSegundos)
        {
            var sufijoOff = ventasOfflinePendientes > 0
                ? $" · {ventasOfflinePendientes} offline"
                : string.Empty;
            var det = cajaAbiertaId.HasValue
                ? $"Desconectada con turno abierto ({FormatearDuracion(segHb)}){sufijoOff}"
                : (ultimoHeartbeatEn.HasValue
                    ? $"Sin señal hace {FormatearDuracion(segHb)}"
                    : "Sin señal registrada");
            return ("SIN_CONEXION", det, segHb, segAct);
        }

        // 2. Terminal online pero sin turno de caja abierto
        if (!cajaAbiertaId.HasValue)
        {
            return ("CERRADA", "Terminal en línea · Sin turno abierto", segHb, segAct);
        }

        // 3. Caja abierta + atendiendo cliente (carrito con ítems)
        if (itemsEnCarrito > 0)
        {
            var det = itemsEnCarrito == 1
                ? "Atendiendo · 1 ítem en carrito"
                : $"Atendiendo · {itemsEnCarrito} ítems en carrito";
            return ("ACTIVA", det, segHb, segAct);
        }

        // 4. Caja abierta + actividad reciente dentro del umbral Activa
        if (segAct <= u.ActivaSegundos)
        {
            return ("ACTIVA", $"Activa · Últ. acción hace {FormatearDuracion(segAct)}", segHb, segAct);
        }

        // 5. Caja abierta + sin actividad por encima del umbral Parada
        if (segAct >= u.ParadaMinutos * 60)
        {
            return ("PARADA", $"Parada hace {FormatearDuracion(segAct)}", segHb, segAct);
        }

        // 6. Caja abierta + libre esperando cliente
        return ("LIBRE", $"Libre · Sin actividad hace {FormatearDuracion(segAct)}", segHb, segAct);
    }

    private static DateTimeOffset? MaxFecha(params DateTimeOffset?[] fechas)
    {
        DateTimeOffset? max = null;
        foreach (var f in fechas)
        {
            if (f.HasValue && (!max.HasValue || f.Value > max.Value))
                max = f.Value;
        }
        return max;
    }

    public static string FormatearDuracion(int segundos)
    {
        if (segundos == int.MaxValue) return "sin datos";
        if (segundos < 60) return $"{segundos}s";
        var mins = segundos / 60;
        if (mins < 60) return $"{mins} min";
        var hs = mins / 60;
        var rem = mins % 60;
        return rem > 0 ? $"{hs}h {rem}m" : $"{hs}h";
    }
}
