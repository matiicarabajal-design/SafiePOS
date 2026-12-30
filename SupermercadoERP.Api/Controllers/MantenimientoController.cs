using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupermercadoERP.Api.Services;
using SupermercadoERP.Application.Mantenimiento;

namespace SupermercadoERP.Api.Controllers;

[ApiController]
[Route("api/v1/mantenimiento")]
[Authorize(Roles = "ADMIN")]
public class MantenimientoController : ControllerBase
{
    private readonly ISistemaRepository _sistema;
    private readonly BackupService _backups;

    public MantenimientoController(ISistemaRepository sistema, BackupService backups)
    {
        _sistema = sistema;
        _backups = backups;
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
}
