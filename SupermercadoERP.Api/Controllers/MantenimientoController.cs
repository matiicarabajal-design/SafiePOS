using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Mantenimiento;

namespace SupermercadoERP.Api.Controllers;

public record ChecklistProduccionItemDto(
    string Codigo,
    string Titulo,
    string Estado,
    string Detalle,
    string AccionDestino
);

public record ChecklistProduccionResumenDto(
    int Listos,
    int Total,
    int Porcentaje,
    bool ListoParaProduccion,
    List<ChecklistProduccionItemDto> Items
);

[ApiController]
[Route("api/v1/mantenimiento")]
[Authorize(Roles = "ADMIN")]
public class MantenimientoController : ControllerBase
{
    private readonly ISistemaRepository _sistema;
    private readonly BackupService _backups;
    private readonly SecretProtector? _secrets;

    public MantenimientoController(
        ISistemaRepository sistema,
        BackupService backups,
        SecretProtector? secrets = null)
    {
        _sistema = sistema;
        _backups = backups;
        _secrets = secrets;
    }

    [HttpGet("backups")]
    public IActionResult ListarBackups() => Ok(new
    {
        carpeta = _backups.CarpetaBackups,
        estado = _backups.ObtenerEstado(),
        archivos = _backups.ListarBackups()
    });

    [HttpPost("backup")]
    public async Task<IActionResult> CrearBackup()
    {
        var (ok, archivo, msg) = await _backups.EjecutarBackupAsync();
        if (!ok) return BadRequest(new { mensaje = msg });
        return Ok(new { archivo, mensaje = msg });
    }

    [HttpPost("backups/{nombre}/verificar")]
    public IActionResult VerificarBackup(string nombre)
    {
        var (valido, detalle) = _backups.VerificarBackup(nombre);
        return Ok(new { valido, detalle });
    }

    [HttpPost("backups/{nombre}/restaurar")]
    public async Task<IActionResult> RestaurarBackup(string nombre)
    {
        var (ok, mensaje) = await _backups.RestaurarBackupAsync(nombre);
        if (!ok) return BadRequest(new { mensaje });
        return Ok(new { mensaje });
    }

    [HttpGet("diagnostico")]
    public async Task<IActionResult> Diagnostico()
    {
        var db = await _sistema.ObtenerDiagnosticoDbAsync();

        return Ok(new
        {
            fechaServidor = DateTimeOffset.Now,
            sistemaOperativo = Environment.OSVersion.ToString(),
            dotnetVersion = Environment.Version.ToString(),
            postgresVersion = db.PostgresVersion,
            totalVentas = db.TotalVentas,
            totalProductos = db.TotalProductos,
            carpetaBackups = _backups.CarpetaBackups,
            cantidadBackups = _backups.ListarBackups().Count,
            estadoBackups = _backups.ObtenerEstado(),
            carpetaLogs = FileLogService.CarpetaLogs,
            ultimosLogs = FileLogService.LeerUltimasLineas(40)
        });
    }

    [HttpGet("checklist-produccion")]
    public async Task<ActionResult<ChecklistProduccionResumenDto>> ChecklistProduccion()
    {
        var st = await _sistema.ObtenerEstadoProduccionDbAsync();
        var backups = _backups.ListarBackups();
        var items = new List<ChecklistProduccionItemDto>();

        // 1. Seguridad de contraseñas ADMIN
        items.Add(st.AdminsConCambioClavePendiente == 0
            ? new ChecklistProduccionItemDto("SEGURIDAD_ADMIN", "Claves de administradores actualizadas", "OK",
                "Ningún administrador tiene pendiente el cambio obligatorio de contraseña.", "USUARIOS")
            : new ChecklistProduccionItemDto("SEGURIDAD_ADMIN", "Claves de administradores actualizadas", "PENDIENTE",
                $"Hay {st.AdminsConCambioClavePendiente} cuenta(s) ADMIN con cambio de contraseña pendiente.", "USUARIOS"));

        // 2. PIN personal de supervisores/admins
        if (st.SupervisoresSinPin > 0)
        {
            items.Add(new ChecklistProduccionItemDto("PIN_SUPERVISOR", "PIN personal de autorizaciones", "ADVERTENCIA",
                $"Hay {st.SupervisoresSinPin} de {st.SupervisoresActivos} supervisor(es) activo(s) sin PIN configurado.", "USUARIOS"));
        }
        else if (st.SupervisoresActivos > 0 || st.AdminsConPin > 0)
        {
            items.Add(new ChecklistProduccionItemDto("PIN_SUPERVISOR", "PIN personal de autorizaciones", "OK",
                $"PIN individual configurado correctamente ({st.SupervisoresActivos} supervisor(es) activos, {st.AdminsConPin} admin(s) con PIN).", "SEGURIDAD_PIN"));
        }
        else
        {
            items.Add(new ChecklistProduccionItemDto("PIN_SUPERVISOR", "PIN personal de autorizaciones", "PENDIENTE",
                "Configurá al menos un PIN personal (supervisor o admin) para autorizar descuentos altos y vaciado de carrito.", "SEGURIDAD_PIN"));
        }

        // 3. Facturación electrónica ARCA / AFIP
        var cuitDigitos = new string((st.FiscalCuit ?? "").Where(char.IsDigit).ToArray());
        var esDemoFiscal = cuitDigitos == "20000000001"
                           || string.Equals(st.FiscalRazonSocial?.Trim(), "Mi Supermercado", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(st.FiscalModo, "SIMULADO", StringComparison.OrdinalIgnoreCase) || esDemoFiscal)
        {
            items.Add(new ChecklistProduccionItemDto("ARCA_FISCAL", "Facturación electrónica ARCA / AFIP", "PENDIENTE",
                $"Modo actual: {st.FiscalModo} (CUIT {st.FiscalCuit}). Cargá Razón Social, CUIT real, .pfx y probá Homologación antes de pasar a Producción.", "FISCAL"));
        }
        else
        {
            string? pwdClaro = null;
            if (!string.IsNullOrWhiteSpace(st.FiscalPfxPasswordProtegida) && _secrets is not null)
            {
                try { pwdClaro = _secrets.Unprotect(st.FiscalPfxPasswordProtegida); } catch { }
            }
            var cert = AfipService.InspeccionarCertificadoPfx(st.FiscalPfxPath, pwdClaro);

            if (!cert.Valido)
            {
                items.Add(new ChecklistProduccionItemDto("ARCA_FISCAL", "Facturación electrónica ARCA / AFIP", "PENDIENTE",
                    $"Modo {st.FiscalModo}, pero el certificado .pfx tiene problemas: {cert.Detalle}", "FISCAL"));
            }
            else if (string.Equals(st.FiscalModo, "HOMOLOGACION", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new ChecklistProduccionItemDto("ARCA_FISCAL", "Facturación electrónica ARCA / AFIP", "ADVERTENCIA",
                    $"Modo HOMOLOGACION con .pfx válido (PV {st.FiscalPuntoVenta:D4}). Al terminar las pruebas con tu contador, cambiá a PRODUCCION.", "FISCAL"));
            }
            else
            {
                var est = (cert.DiasParaVencer.HasValue && cert.DiasParaVencer.Value <= 30) ? "ADVERTENCIA" : "OK";
                items.Add(new ChecklistProduccionItemDto("ARCA_FISCAL", "Facturación electrónica ARCA / AFIP", est,
                    $"Modo PRODUCCION · PV {st.FiscalPuntoVenta:D4} · {cert.Detalle}", "FISCAL"));
            }
        }

        // 4. Backups locales + verificación SHA-256
        if (backups.Count == 0)
        {
            items.Add(new ChecklistProduccionItemDto("BACKUPS_LOCALES", "Backup local verificado (.sha256)", "PENDIENTE",
                "Todavía no hay backups generados. Creá un backup manual y verificá su integridad antes de abrir al público.", "BACKUPS"));
        }
        else
        {
            var ultimo = backups[0];
            var (valido, det) = _backups.VerificarBackup(ultimo.Nombre);
            items.Add(valido
                ? new ChecklistProduccionItemDto("BACKUPS_LOCALES", "Backup local verificado (.sha256)", "OK",
                    $"{backups.Count} respaldo(s). Último: {ultimo.Nombre} ({det})", "BACKUPS")
                : new ChecklistProduccionItemDto("BACKUPS_LOCALES", "Backup local verificado (.sha256)", "PENDIENTE",
                    $"El último backup ({ultimo.Nombre}) falló verificación: {det}", "BACKUPS"));
        }

        // 5. Copia externa de backups (pendrive / NAS / Drive)
        if (string.IsNullOrWhiteSpace(st.BackupCarpetaExterna))
        {
            items.Add(new ChecklistProduccionItemDto("BACKUP_EXTERNO", "Copia externa de backups (pendrive / NAS / nube)", "ADVERTENCIA",
                "Sin carpeta externa configurada. Recomendado configurar un disco externo, NAS o carpeta sincronizada.", "OPERACION_PISO"));
        }
        else if (!Directory.Exists(st.BackupCarpetaExterna))
        {
            items.Add(new ChecklistProduccionItemDto("BACKUP_EXTERNO", "Copia externa de backups (pendrive / NAS / nube)", "PENDIENTE",
                $"La carpeta externa configurada ('{st.BackupCarpetaExterna}') no existe o está desconectada.", "OPERACION_PISO"));
        }
        else
        {
            items.Add(new ChecklistProduccionItemDto("BACKUP_EXTERNO", "Copia externa de backups (pendrive / NAS / nube)", "OK",
                $"Carpeta externa accesible: {st.BackupCarpetaExterna}", "OPERACION_PISO"));
        }

        // 6. Catálogo de productos cargado
        items.Add(st.ProductosActivos >= 10
            ? new ChecklistProduccionItemDto("CATALOGO_PRODUCTOS", "Catálogo de productos cargado", "OK",
                $"{st.ProductosActivos:N0} producto(s) activo(s) listos para vender.", "PRODUCTOS")
            : new ChecklistProduccionItemDto("CATALOGO_PRODUCTOS", "Catálogo de productos cargado", "ADVERTENCIA",
                $"Solo hay {st.ProductosActivos} producto(s) activo(s). Podés importar tu lista masiva desde Productos → Importar CSV.", "PRODUCTOS"));

        // 7. Reglas operativas y esquema BD
        items.Add(new ChecklistProduccionItemDto("ESQUEMA_BD", "Base de datos y reglas operativas", "OK",
            $"Migración {st.UltimaMigracion ?? "N/A"} · Política fiados: {st.PoliticaFiado} · Tope sin DNI: ${st.TopeSinDni:N0}.", "OPERACION_PISO"));

        var listos = items.Count(i => i.Estado == "OK");
        var total = items.Count;
        var pct = total > 0 ? (int)Math.Round((listos * 100.0) / total) : 0;
        var listoTotal = items.All(i => i.Estado == "OK");

        return Ok(new ChecklistProduccionResumenDto(listos, total, pct, listoTotal, items));
    }
}
