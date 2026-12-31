using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SupermercadoERP.Desktop.Services;

public enum TourRol
{
    Cajero,
    Supervisor,
    Admin
}

public record TourStep(
    string Id,
    string Titulo,
    string Descripcion,
    string TargetControlName,
    bool EsInteractivo = false,
    string? AccionEsperada = null,
    string? PromptAccion = null,
    string? FeedbackAlCompletar = null,
    string? FallbackControlName = null
);

public record GuiaEstadoPersistido(
    List<string> UsuariosCompletados
);

/// <summary>
/// Define los recorridos guiados por rol (CAJERO, SUPERVISOR, ADMIN) y persiste por usuario
/// si ya completó o saltó su primera visita guiada.
/// Mantener sincronizado con docs/visita-guiada-cambios.txt.
/// </summary>
public static class GuidedTourService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string RutaPorDefecto => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SupermercadoERP",
        "guia-estado.json");

    public static TourRol ResolverRol(string? rol) => (rol ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "ADMIN" => TourRol.Admin,
        "SUPERVISOR" => TourRol.Supervisor,
        _ => TourRol.Cajero
    };

    public static string NombreRolLegible(TourRol rol) => rol switch
    {
        TourRol.Admin => "ADMINISTRADOR",
        TourRol.Supervisor => "SUPERVISOR",
        _ => "CAJERO"
    };

    public static IReadOnlyList<TourStep> ObtenerPasos(TourRol rol) => rol switch
    {
        TourRol.Admin => PasosAdmin,
        TourRol.Supervisor => PasosSupervisor,
        _ => PasosCajero
    };

    public static bool HaCompletadoGuia(string? username, string? rutaPersonalizada = null)
    {
        var key = NormalizarUsuario(username);
        if (string.IsNullOrEmpty(key)) return true;

        var estado = CargarEstado(rutaPersonalizada);
        return estado.UsuariosCompletados.Any(u => string.Equals(u, key, StringComparison.OrdinalIgnoreCase));
    }

    public static void MarcarCompletada(string? username, string? rutaPersonalizada = null)
    {
        var key = NormalizarUsuario(username);
        if (string.IsNullOrEmpty(key)) return;

        var estado = CargarEstado(rutaPersonalizada);
        if (!estado.UsuariosCompletados.Any(u => string.Equals(u, key, StringComparison.OrdinalIgnoreCase)))
        {
            estado.UsuariosCompletados.Add(key);
            GuardarEstado(estado, rutaPersonalizada);
        }
    }

    public static void ReiniciarParaUsuario(string? username, string? rutaPersonalizada = null)
    {
        var key = NormalizarUsuario(username);
        if (string.IsNullOrEmpty(key)) return;

        var estado = CargarEstado(rutaPersonalizada);
        if (estado.UsuariosCompletados.RemoveAll(u => string.Equals(u, key, StringComparison.OrdinalIgnoreCase)) > 0)
            GuardarEstado(estado, rutaPersonalizada);
    }

    private static string NormalizarUsuario(string? username) =>
        (username ?? string.Empty).Trim().ToLowerInvariant();

    private static GuiaEstadoPersistido CargarEstado(string? rutaPersonalizada)
    {
        var ruta = rutaPersonalizada ?? RutaPorDefecto;
        try
        {
            if (!File.Exists(ruta))
                return new GuiaEstadoPersistido(new List<string>());

            var json = File.ReadAllText(ruta);
            var parsed = JsonSerializer.Deserialize<GuiaEstadoPersistido>(json, JsonOpts);
            return parsed?.UsuariosCompletados is not null
                ? parsed
                : new GuiaEstadoPersistido(new List<string>());
        }
        catch
        {
            return new GuiaEstadoPersistido(new List<string>());
        }
    }

    private static void GuardarEstado(GuiaEstadoPersistido estado, string? rutaPersonalizada)
    {
        var ruta = rutaPersonalizada ?? RutaPorDefecto;
        try
        {
            var dir = Path.GetDirectoryName(ruta);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = ruta + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(estado, JsonOpts));
            File.Move(tmp, ruta, overwrite: true);
        }
        catch
        {
            // No bloquear el uso del POS si falla la escritura local
        }
    }

    // ==================== RECORRIDO CAJERO (8 PASOS) ====================
    private static readonly IReadOnlyList<TourStep> PasosCajero =
    [
        new(
            Id: "cajero_1_header",
            Titulo: "1. Verificá tu estado al arrancar",
            Descripcion: "Acá arriba ves tu estado de caja (verde abierta / rojo cerrada), tu usuario y el estado de conexión con el servidor. Si alguna vez se corta la red con tu caja ya abierta, podés seguir cobrando en Modo Offline (ticket provisorio sin CAE) y las ventas se sincronizan solas al volver la conexión.",
            TargetControlName: "PanelEstadoHeader"
        ),
        new(
            Id: "cajero_2_caja",
            Titulo: "2. Abrí tu turno de caja",
            Descripcion: "Antes de cobrar la primera venta del día, abrí tu caja ingresando el fondo inicial de cambio. Tu turno queda vinculado a tu usuario y al finalizar podés imprimir el comprobante térmico de arqueo/cierre.",
            TargetControlName: "BtnNavCaja",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CAJA",
            PromptAccion: "Tocá 'Caja y Arqueos' para ver cómo se abre y cierra el turno",
            FeedbackAlCompletar: "¡Perfecto! En este panel ingresás el fondo inicial para abrir tu turno y, al finalizar la jornada, cargás el efectivo contado y podés imprimir el ticket de arqueo."
        ),
        new(
            Id: "cajero_3_buscador",
            Titulo: "3. Escaneá o buscá productos [F2]",
            Descripcion: "Pasá el código de barras por el lector o escribí el nombre del producto (podés elegir con ↑ ↓ y Enter). También reconoce etiquetas pesables de balanza y abajo tenés accesos rápidos para Panadería o Verdulería.",
            TargetControlName: "PanelBuscadorPos",
            EsInteractivo: true,
            AccionEsperada: "ENFOCAR_BUSCADOR",
            PromptAccion: "Hacé clic en el buscador de productos para probarlo",
            FeedbackAlCompletar: "¡Excelente! Cada vez que presiones F2 el cursor vuelve directo acá para seguir escaneando rápido."
        ),
        new(
            Id: "cajero_4_carrito",
            Titulo: "4. Controlá el carrito y los descuentos",
            Descripcion: "Desde acá ajustás cantidades (+ / −), descuentos por ítem o quitás productos. Recordá que descuentos mayores al 10% o vaciar el carrito completo piden el PIN de un Supervisor.",
            TargetControlName: "PanelCarritoPos"
        ),
        new(
            Id: "cajero_5_pagos",
            Titulo: "5. Elegí el medio de pago y el vuelto",
            Descripcion: "Seleccioná Efectivo (con billetes rápidos y vuelto integrado en la tarjeta oscura de total), Débito, Crédito, QR/Transferencia o Cuenta Corriente (requiere elegir cliente). Con '+ Mixto' combinás dos medios en la misma venta.",
            TargetControlName: "PanelMediosPagoPos",
            EsInteractivo: true,
            AccionEsperada: "SELECCIONAR_MEDIO_PAGO",
            PromptAccion: "Tocá cualquier medio de pago para ver cómo cambia el panel",
            FeedbackAlCompletar: "¡Muy bien! Según el medio elegido se muestran automáticamente billetes/vuelto, tarjetas con promo o cobro QR dinámico."
        ),
        new(
            Id: "cajero_6_espera",
            Titulo: "6. ¿El cliente se olvidó algo? Ponelo en espera [F6]",
            Descripcion: "Con 'Espera [F6]' pausás el carrito actual sin perder ningún producto para atender al siguiente cliente. Luego lo retomás en un clic desde el botón 'En espera' arriba a la derecha.",
            TargetControlName: "BtnEsperaPos"
        ),
        new(
            Id: "cajero_7_cobrar",
            Titulo: "7. Cobrá y emití el ticket [F8]",
            Descripcion: "Presioná este botón (o F8) para confirmar la venta: descuenta stock, registra el pago en tu arqueo, emite ticket y factura ARCA si está activa. (No lo tocamos ahora para no crear una venta falsa.)",
            TargetControlName: "BtnCobrarPos"
        ),
        new(
            Id: "cajero_8_guia",
            Titulo: "8. Cierre del día y botón de Guía",
            Descripcion: "Al terminar tu turno cerrá tu caja desde 'Caja y Arqueos'. Y cuando quieras repasar este recorrido o tengas dudas, hacé clic en '? Guía' acá arriba en cualquier momento.",
            TargetControlName: "BtnGuiaNav"
        )
    ];

    // ==================== RECORRIDO SUPERVISOR (8 PASOS — PANEL OPERATIVO DE PISO) ====================
    private static readonly IReadOnlyList<TourStep> PasosSupervisor =
    [
        new(
            Id: "sup_1_mipin",
            Titulo: "1. Configurá tu PIN personal de Supervisor",
            Descripcion: "Como SUPERVISOR ingresás directo a tu Panel Operativo de Turno. Tu primer paso es definir un PIN numérico único (4 a 10 dígitos): cada vez que autorices a un cajero quedará tu nombre, la caja y la hora en auditoría.",
            TargetControlName: "BtnSideMiPin",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_MI_PIN",
            PromptAccion: "Tocá 'Mi PIN Personal' en la barra lateral para configurar tu clave",
            FeedbackAlCompletar: "¡Genial! Desde acá definís o cambiás tu PIN personal sin necesidad de pedirle a un administrador.",
            FallbackControlName: "BtnNavMiPin"
        ),
        new(
            Id: "sup_2_caja",
            Titulo: "2. Monitor de Cajas en Vivo y arqueos",
            Descripcion: "En tu Panel Operativo ves en tiempo real el Monitor de Cajas (ACTIVA, LIBRE, PARADA, SIN CONEXIÓN o CERRADA, y aviso de retiro si supera el tope de efectivo en cajón) y saltás al arqueo en 1 clic. En 'Caja y Arqueos' además consultás historial, ticket térmico Z/X y movimientos manuales.",
            TargetControlName: "BtnSideCaja",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CAJA",
            PromptAccion: "Tocá 'Caja y Arqueos' para ver el control de turnos",
            FeedbackAlCompletar: "¡Perfecto! Acá supervisás el arqueo detallado por medio de pago, imprimís el cierre térmico y controlás los movimientos de cada turno.",
            FallbackControlName: "BtnNavCaja"
        ),
        new(
            Id: "sup_3_ventas",
            Titulo: "3. Buscá ventas, devoluciones y contracargos",
            Descripcion: "Entrá a Ventas para buscar cualquier ticket por #número, cliente, rango de fechas, estado o medio de pago con paginación. Podés reimprimir sin mezclar Factura con NC, registrar devoluciones parciales con ticket térmico de devolución y conciliar reversas en la pestaña Contracargos.",
            TargetControlName: "BtnSideVentas",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_VENTAS",
            PromptAccion: "Tocá 'Ventas y Devoluciones' para abrir el buscador de tickets",
            FeedbackAlCompletar: "¡Muy bien! Usá los filtros superiores para ubicar cualquier venta, 'Detalle' para anular/reimprimir, 'Devoluciones' para imprimir NC/comprobantes y 'Contracargos' para reversas pendientes.",
            FallbackControlName: "BtnNavVentas"
        ),
        new(
            Id: "sup_4_clientes",
            Titulo: "4. Controlá Clientes y Cuenta Corriente",
            Descripcion: "Registrá pagos de clientes fiados en 1 clic (cancela primero las facturas más antiguas por FIFO, o tildá imputación manual por comprobante), imprimí el recibo térmico y auditá límites de crédito.",
            TargetControlName: "BtnSideClientes",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CLIENTES",
            PromptAccion: "Tocá 'Clientes y Cta. Cte.' para abrir Cuenta Corriente",
            FeedbackAlCompletar: "¡Listo! Desde acá cobrás deudas con imputación automática o por factura puntual, entregás recibo térmico y controlás límites.",
            FallbackControlName: "BtnNavClientes"
        ),
        new(
            Id: "sup_5_stock",
            Titulo: "5. Stock, vencimientos, faltantes e inventario",
            Descripcion: "Todo lo físico de góndola y depósito está unificado acá: Movimientos de Stock, Vencimientos / Lotes FEFO, Faltantes y Reposición (para armar pedidos a proveedores) y Toma de Inventario Físico.",
            TargetControlName: "BtnSideStock",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_STOCK",
            PromptAccion: "Tocá 'Stock e Inventario' para explorar este módulo unificado",
            FeedbackAlCompletar: "¡Excelente! Movimientos, vencimientos, reposición e inventario físico quedan ordenados en una sola pantalla.",
            FallbackControlName: "BtnNavStock"
        ),
        new(
            Id: "sup_6_productos",
            Titulo: "6. Catálogo, Recepción rápida, Precios y Etiquetas",
            Descripcion: "Desde las 5 secciones ordenadas gestionás el Catálogo paginado, Recepción rápida (en 2do lugar), Precios/Listas/Etiquetas (con botón 'Precios mod. hoy' para imprimir solo las góndolas que cambiaron hoy), CSV y Categorías + EANs.",
            TargetControlName: "BtnSideProductos",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_PRODUCTOS",
            PromptAccion: "Tocá 'Productos y Precios' para ver el catálogo simplificado",
            FeedbackAlCompletar: "¡Perfecto! Los cambios de precios y combos se reflejan al instante en todas las cajas de la red.",
            FallbackControlName: "BtnNavProductos"
        ),
        new(
            Id: "sup_7_mas",
            Titulo: "7. Promociones, Combos y Compras a proveedores",
            Descripcion: "Desde la barra lateral accedés directo a 'Promociones y Tarjetas' (ofertas y Combos / Mix & Match) y a 'Compras y Proveedores' (con alerta automática de venta a pérdida si el nuevo costo supera tu precio de venta, para corregirlo en el acto).",
            TargetControlName: "BtnSideTarjetas",
            FallbackControlName: "BtnNavMas"
        ),
        new(
            Id: "sup_8_guia",
            Titulo: "8. POS en 1 clic cuando cubrís caja y Guía siempre a mano",
            Descripcion: "Cuando necesites cubrir una caja en hora pico, tocá 'Abrir POS / Caja' abajo a la izquierda (y '← Panel Supervisor' para volver). Si necesitás repasar cualquier flujo, abrí '? Guía'.",
            TargetControlName: "BtnSideGuia",
            FallbackControlName: "BtnGuiaNav"
        )
    ];

    // ==================== RECORRIDO ADMIN (8 PASOS — BACK-OFFICE EJECUTIVO) ====================
    private static readonly IReadOnlyList<TourStep> PasosAdmin =
    [
        new(
            Id: "admin_1_dashboard",
            Titulo: "1. Tu Back-Office Ejecutivo y Monitor de Cajas en Vivo",
            Descripcion: "Como ADMIN ingresás directo a tu Back-Office ejecutivo: Monitor de Cajas en Vivo (con estado por terminal en tiempo real), tarjetas clickeables, salud operativa (ARCA .pfx, backups, contingencia y contracargos) y Control Antifraude (hoy) con exportación CSV desde 'Auditoría y Antifraude'.",
            TargetControlName: "BtnSideDashboard",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_DASHBOARD",
            PromptAccion: "Tocá 'Dashboard Ejecutivo' en la barra lateral para actualizar el tablero",
            FeedbackAlCompletar: "¡Excelente! Tocá cualquier tarjeta (Lotes, Stock Bajo, Ventas) o chip antifraude para saltar directo al detalle, o entrá a 'Auditoría y Antifraude' para exportar CSV.",
            FallbackControlName: "BtnNavDashboard"
        ),
        new(
            Id: "admin_2_usuarios",
            Titulo: "2. Armá tu equipo: Usuarios, Roles y PINs",
            Descripcion: "Desde 'Usuarios y Roles' creás cuentas de CAJERO, SUPERVISOR y ADMIN. Cada usuario nuevo cambia su contraseña al ingresar y desde la misma tabla podés ver y asignar el PIN individual de cada supervisor.",
            TargetControlName: "BtnSideUsuarios",
            FallbackControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_3_config",
            Titulo: "3. Modo Cajero, Monitor de Cajas, Backups y Producción",
            Descripcion: "En Configuración (con menú vertical ordenado) administrás Operación de Piso (Modo Cajero ON/OFF, umbrales y tope de efectivo del Monitor de Cajas, accesos rápidos del POS), Terminal/Periféricos/QR Multicaja, Backups .sha256 y el semáforo 'Puesta en Producción'.",
            TargetControlName: "BtnSideConfig",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CONFIGURACION",
            PromptAccion: "Tocá 'Configuración' para revisar Operación de Piso y el semáforo",
            FeedbackAlCompletar: "¡Perfecto! En 'Operación de Piso' activás o desactivás el Modo Cajero para ADMIN y personalizás los accesos rápidos de caja.",
            FallbackControlName: "BtnNavConfiguracion"
        ),
        new(
            Id: "admin_4_fiscal",
            Titulo: "4. Facturación electrónica ARCA / AFIP",
            Descripcion: "En 'Facturación ARCA / AFIP' elegís el certificado .pfx con el botón 'Examinar...', validás la conexión en 1 clic ('Probar conexión ARCA y .pfx'), revisás comprobantes y reintentás la cola de contingencia (Facturas y Notas de Crédito).",
            TargetControlName: "BtnSideFiscal",
            FallbackControlName: "BadgeModoFiscalHeader"
        ),
        new(
            Id: "admin_5_promos",
            Titulo: "5. Promociones, Combos Mix & Match, Stock y Productos",
            Descripcion: "En 'Promociones y Tarjetas' unificaste descuentos bancarios, ofertas por cantidad y Combos / Mix & Match (3x2 combinando sabores, combos precio fijo, 2da al X%). Además Stock reúne Lotes + Reposición y Productos agrupa Categorías + EANs en 5 secciones.",
            TargetControlName: "BtnSideTarjetas",
            FallbackControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_6_ventas",
            Titulo: "6. Buscador de Ventas, comprobantes térmicos y Contracargos",
            Descripcion: "Buscá tickets por #número, cliente, fechas, estado o medio de pago con paginación; reimprimí Facturas A4/térmicas sin mezclar Notas de Crédito, emití tickets de devolución/NC, arqueo y recibo de Cta. Cte., y controlá reversas en 'Contracargos'.",
            TargetControlName: "BtnSideVentas",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_VENTAS",
            PromptAccion: "Tocá 'Ventas y Devoluciones' para abrir el buscador y auditoría",
            FeedbackAlCompletar: "¡Muy bien! Toda anulación y devolución deja rastro completo, calcula alícuotas IVA reales en la NC y encola automáticamente si falla ARCA.",
            FallbackControlName: "BtnNavVentas"
        ),
        new(
            Id: "admin_7_reportes",
            Titulo: "7. Cierre del día y del mes: Reportes y Libro IVA",
            Descripcion: "Desde 'Reportes' consultás el resumen diario neto por medio de pago, gastos, rentabilidad (ya descontando devoluciones) y exportás los CSV de Libro IVA Ventas (incluyendo Notas de Crédito) y Compras para tu contador.",
            TargetControlName: "BtnSideReportes",
            FallbackControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_8_guia",
            Titulo: "8. Centro de Guías (¡y capacitación de equipo!)",
            Descripcion: "Desde '? Guía' podés repetir este recorrido cuando quieras y, como ADMIN, también podés lanzar las guías de CAJERO o SUPERVISOR (muestra temporalmente el POS) para capacitar personal nuevo directamente en pantalla.",
            TargetControlName: "BtnSideGuia",
            FallbackControlName: "BtnGuiaNav"
        )
    ];
}
