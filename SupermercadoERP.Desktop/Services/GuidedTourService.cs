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
            Descripcion: "Acá arriba ves tu estado de caja (verde abierta / rojo cerrada), tu usuario y el estado de conexión con el servidor. Si alguna vez se corta la red, aparece un aviso rojo y el cobro queda protegido contra duplicados.",
            TargetControlName: "PanelEstadoHeader"
        ),
        new(
            Id: "cajero_2_caja",
            Titulo: "2. Abrí tu turno de caja",
            Descripcion: "Antes de cobrar la primera venta del día, abrí tu caja ingresando el fondo inicial de cambio. Tu turno queda vinculado a tu usuario para que nadie más cobre en tu caja.",
            TargetControlName: "BtnNavCaja",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CAJA",
            PromptAccion: "Tocá 'Caja y Arqueos' para ver cómo se abre y cierra el turno",
            FeedbackAlCompletar: "¡Perfecto! En este panel ingresás el fondo inicial para abrir tu turno y, al finalizar la jornada, cargás el efectivo contado para hacer el cierre."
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
            Descripcion: "Seleccioná Efectivo (con billetes rápidos y cálculo automático de vuelto), Débito, Crédito, QR/Transferencia o Cuenta Corriente (requiere elegir cliente). Con '+ Pago mixto' podés combinar dos medios en la misma venta.",
            TargetControlName: "PanelMediosPagoPos",
            EsInteractivo: true,
            AccionEsperada: "SELECCIONAR_MEDIO_PAGO",
            PromptAccion: "Tocá cualquier medio de pago para ver cómo cambia el panel",
            FeedbackAlCompletar: "¡Muy bien! Según el medio elegido se muestran automáticamente billetes/vuelto, tarjetas con promo o cobro QR."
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

    // ==================== RECORRIDO SUPERVISOR (8 PASOS) ====================
    private static readonly IReadOnlyList<TourStep> PasosSupervisor =
    [
        new(
            Id: "sup_1_mipin",
            Titulo: "1. Configurá tu PIN personal de Supervisor",
            Descripcion: "Tu primer paso es definir un PIN numérico único (4 a 10 dígitos). Cada vez que autorices a un cajero (descuentos altos o vaciar carrito), quedará tu nombre, la caja y la hora en auditoría.",
            TargetControlName: "BtnNavMiPin",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_MI_PIN",
            PromptAccion: "Tocá 'Mi PIN' para ver dónde configurar tu clave personal",
            FeedbackAlCompletar: "¡Genial! Desde acá definís o cambiás tu PIN personal sin necesidad de pedirle a un administrador.",
            FallbackControlName: "BtnNavConfiguracion"
        ),
        new(
            Id: "sup_2_caja",
            Titulo: "2. Supervisá arqueos y movimientos de caja",
            Descripcion: "A diferencia de los cajeros, vos podés ver el efectivo esperado en tiempo real, el historial de turnos y registrar ingresos o egresos manuales (retiros, refuerzos de cambio, pagos).",
            TargetControlName: "BtnNavCaja",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CAJA",
            PromptAccion: "Tocá 'Caja y Arqueos' para ver el control de turnos",
            FeedbackAlCompletar: "¡Perfecto! Acá supervisás el arqueo detallado por medio de pago y los movimientos de cada turno."
        ),
        new(
            Id: "sup_3_ventas",
            Titulo: "3. Gestioná anulaciones, devoluciones y contracargos",
            Descripcion: "Ante un error de cobro o un producto devuelto, entrá a Ventas. Podés anular tickets completos (pide confirmación si afecta efectivo de otra caja abierta), registrar devoluciones parciales con referencia de reversa electrónica y conciliar reversas pendientes en la pestaña Contracargos.",
            TargetControlName: "BtnNavVentas",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_VENTAS",
            PromptAccion: "Tocá 'Ventas' para abrir el historial de tickets",
            FeedbackAlCompletar: "¡Muy bien! Usá 'Detalle' (anular/reimprimir), 'Devoluciones' (parciales y reintento de NC) y 'Contracargos' (reversas de tarjeta/QR pendientes). Stock y Cta. Cte. se ajustan solos."
        ),
        new(
            Id: "sup_4_clientes",
            Titulo: "4. Controlá Clientes y Cuenta Corriente",
            Descripcion: "Registrá pagos de clientes fiados, consultá deudas o saldos a favor y auditá el historial de cargos y abonos de cada cliente.",
            TargetControlName: "BtnNavClientes",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CLIENTES",
            PromptAccion: "Tocá 'Clientes' para abrir Cuenta Corriente",
            FeedbackAlCompletar: "¡Listo! Desde acá cobrás deudas de cuenta corriente y controlás límites de crédito."
        ),
        new(
            Id: "sup_5_stock",
            Titulo: "5. Reposición, vencimientos e inventario",
            Descripcion: "Revisá alertas de stock bajo, registrá ajustes de mercadería, controlá lotes próximos a vencer (el aviso superior de vencimientos también te lleva directo a Lotes) y realizá conteos de inventario físico.",
            TargetControlName: "BtnNavStock",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_STOCK",
            PromptAccion: "Tocá 'Stock e Inventario' para explorar este módulo",
            FeedbackAlCompletar: "¡Excelente! Todo movimiento manual queda auditado con usuario, fecha y motivo."
        ),
        new(
            Id: "sup_6_productos",
            Titulo: "6. Mantené el catálogo y los precios al día",
            Descripcion: "Dá de alta productos nuevos, actualizá precios, cargá códigos alternativos o bultos/packs para agilizar el escaneo en caja.",
            TargetControlName: "BtnNavProductos",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_PRODUCTOS",
            PromptAccion: "Tocá 'Productos' para ver el catálogo",
            FeedbackAlCompletar: "¡Perfecto! Los cambios de precios se reflejan al instante en todas las cajas de la red."
        ),
        new(
            Id: "sup_7_mas",
            Titulo: "7. Compras a proveedores y categorías",
            Descripcion: "En el menú 'Más ▾' tenés acceso a Categorías y a Compras y Proveedores para ingresar facturas de mercadería y actualizar costos y stock.",
            TargetControlName: "BtnNavMas"
        ),
        new(
            Id: "sup_8_guia",
            Titulo: "8. POS disponible y Guía siempre a mano",
            Descripcion: "También podés operar el POS normalmente cuando cubrís una caja. Si necesitás repasar cualquier flujo, abrí '? Guía' acá arriba.",
            TargetControlName: "BtnGuiaNav"
        )
    ];

    // ==================== RECORRIDO ADMIN (8 PASOS) ====================
    private static readonly IReadOnlyList<TourStep> PasosAdmin =
    [
        new(
            Id: "admin_1_dashboard",
            Titulo: "1. Tu tablero interactivo y control antifraude",
            Descripcion: "Arrancá el día mirando ventas, lotes en alerta, stock bajo y Control Antifraude (hoy): todas las tarjetas y chips de alerta son clickeables para ir directo al detalle, y en 'Más ▾ → Auditoría y Antifraude' podés filtrar y buscar el registro inmutable completo.",
            TargetControlName: "BtnNavDashboard",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_DASHBOARD",
            PromptAccion: "Tocá 'Dashboard' para abrir el resumen ejecutivo interactivo",
            FeedbackAlCompletar: "¡Excelente! Tocá cualquier tarjeta (Lotes, Stock Bajo, Ventas) o chip antifraude para saltar directo a la pantalla exacta, o entrá desde 'Más ▾ → Auditoría y Antifraude'."
        ),
        new(
            Id: "admin_2_usuarios",
            Titulo: "2. Armá tu equipo: Usuarios, Roles y PINs",
            Descripcion: "Desde 'Más ▾ → Usuarios y Roles' creás cuentas de CAJERO, SUPERVISOR y ADMIN. Cada usuario nuevo cambia su contraseña al ingresar y desde la misma tabla podés ver y asignar el PIN individual de cada supervisor.",
            TargetControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_3_config",
            Titulo: "3. Reglas del local, backups y Puesta en Producción",
            Descripcion: "En Configuración administrás Operación de Piso (venta sin stock, arqueo ciego, política de fiados, carpeta externa), Backups con .sha256, Terminal/Impresora/Balanza, Mercado Pago QR y la pestaña 'Puesta en Producción' con el semáforo en vivo de qué falta para abrir al público.",
            TargetControlName: "BtnNavConfiguracion",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_CONFIGURACION",
            PromptAccion: "Tocá 'Configuración' para revisar las pestañas de control",
            FeedbackAlCompletar: "¡Perfecto! Usá la pestaña 'Puesta en Producción' para verificar con un clic todo lo que necesita el local antes de salir a producción."
        ),
        new(
            Id: "admin_4_fiscal",
            Titulo: "4. Facturación electrónica ARCA / AFIP",
            Descripcion: "El indicador superior avisa siempre si estás en modo SIMULADO u HOMOLOGACION. En 'Más ▾ → Facturación ARCA / AFIP' cargás el certificado .pfx, validás la conexión en 1 clic ('Probar conexión ARCA y .pfx'), revisás comprobantes y reintentás la cola de contingencia (Facturas y Notas de Crédito).",
            TargetControlName: "BadgeModoFiscalHeader",
            FallbackControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_5_promos",
            Titulo: "5. Tarjetas, promociones y compras",
            Descripcion: "En 'Más ▾' también configurás Tarjetas y Promociones (descuentos por banco/medio), Categorías y Compras/Proveedores para llevar las cuentas al día.",
            TargetControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_6_ventas",
            Titulo: "6. Ventas, devoluciones, Notas de Crédito y contracargos",
            Descripcion: "Auditá tickets emitidos, reimprimí facturas A4 o térmicas, revisá anulaciones, gestioná devoluciones parciales (con tope de efectivo, referencia de reversa y reintento de NC) y controlá reversas electrónicas en la pestaña Contracargos.",
            TargetControlName: "BtnNavVentas",
            EsInteractivo: true,
            AccionEsperada: "ABRIR_VENTAS",
            PromptAccion: "Tocá 'Ventas' para abrir el panel de auditoría de comprobantes",
            FeedbackAlCompletar: "¡Muy bien! Toda anulación y devolución deja rastro completo, calcula alícuotas IVA reales en la NC y encola automáticamente si falla ARCA."
        ),
        new(
            Id: "admin_7_reportes",
            Titulo: "7. Cierre del día y del mes: Reportes y Libro IVA",
            Descripcion: "Desde 'Más ▾ → Reportes' consultás el resumen diario neto por medio de pago, gastos, rentabilidad (ya descontando devoluciones) y exportás los CSV de Libro IVA Ventas (incluyendo Notas de Crédito) y Compras para tu contador.",
            TargetControlName: "BtnNavMas"
        ),
        new(
            Id: "admin_8_guia",
            Titulo: "8. Centro de Guías (¡y capacitación de equipo!)",
            Descripcion: "Desde '? Guía' podés repetir este recorrido cuando quieras y, como ADMIN, también podés lanzar las guías de CAJERO o SUPERVISOR para capacitar personal nuevo directamente en pantalla.",
            TargetControlName: "BtnGuiaNav"
        )
    ];
}
