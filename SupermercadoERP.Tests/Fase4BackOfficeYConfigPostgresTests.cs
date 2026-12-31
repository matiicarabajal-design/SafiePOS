using Npgsql;
using SupermercadoERP.Application.Configuracion;
using SupermercadoERP.Desktop.Services;
using SupermercadoERP.Desktop.ViewModels;
using SupermercadoERP.Infrastructure.Repositories;
using SupermercadoERP.Tests.Integration;
using Xunit;
using AppConfigOperativaDto = SupermercadoERP.Application.Configuracion.ConfiguracionOperativaDto;

namespace SupermercadoERP.Tests;

public class Fase4BackOfficeYConfigPostgresTests : IClassFixture<PostgresTestDatabase>
{
    private readonly PostgresTestDatabase _db;

    public Fase4BackOfficeYConfigPostgresTests(PostgresTestDatabase db)
    {
        _db = db;
    }

    [Fact]
    public async Task ConfiguracionOperativa_AdminModoCajero_DefaultFalseYPersisteEnPostgres()
    {
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var repo = new ConfiguracionOperativaRepository(ds);

        var inicial = await repo.ObtenerAsync();
        Assert.False(inicial.AdminModoCajero);

        // Activar Modo Cajero para ADMIN
        await repo.GuardarAsync(new AppConfigOperativaDto(
            PermitirVentaSinStock: inicial.PermitirVentaSinStock,
            ArqueoCiegoCajero: inicial.ArqueoCiegoCajero,
            TopeConsumidorFinalSinDni: inicial.TopeConsumidorFinalSinDni,
            FacturarAutomaticoAlCobrar: inicial.FacturarAutomaticoAlCobrar,
            BackupCarpetaExterna: inicial.BackupCarpetaExterna,
            PoliticaAnulacionFiadoPagado: inicial.PoliticaAnulacionFiadoPagado,
            AdminModoCajero: true));

        var activado = await repo.ObtenerAsync();
        Assert.True(activado.AdminModoCajero);

        // Desactivar nuevamente -> vuelve a OFF
        await repo.GuardarAsync(activado with { AdminModoCajero = false });
        var desactivado = await repo.ObtenerAsync();
        Assert.False(desactivado.AdminModoCajero);
    }

    [Fact]
    public void MainWindowViewModel_BackOfficeAdminPorDefectoYModoCajeroControlaAccesoPos()
    {
        var terminal = new TerminalConfig(1, 1, "Caja 1", "http://127.0.0.1:59999");
        var api = new ApiService(terminal.ApiUrl);
        var vm = new MainWindowViewModel(terminal, api);

        // ADMIN con Modo Cajero OFF -> Back-Office exclusivo
        vm.EstaAutenticado = true;
        vm.EsAdmin = true;
        vm.EsSupervisor = false;
        vm.AdminModoCajero = false;

        Assert.True(vm.MostrarBackOfficeAdmin);
        Assert.False(vm.MostrarVistaPos);
        Assert.False(vm.MostrarBotonIrAPosDesdeDashboard);
        Assert.Equal("Modo Cajero: OFF", vm.TextoEstadoModoCajeroAdmin);

        // Intentar entrar al POS con Modo Cajero OFF queda bloqueado en Back-Office
        vm.EntrarAlPosComoAdminCommand.Execute(null);
        Assert.True(vm.MostrarBackOfficeAdmin);
        Assert.False(vm.MostrarVistaPos);

        // Al activar Modo Cajero ON -> puede pasar al POS y volver al Back-Office
        vm.AdminModoCajero = true;
        Assert.True(vm.MostrarBackOfficeAdmin);
        Assert.True(vm.MostrarBotonIrAPosDesdeDashboard);
        Assert.Equal("Modo Cajero: ON", vm.TextoEstadoModoCajeroAdmin);

        vm.EntrarAlPosComoAdminCommand.Execute(null);
        Assert.False(vm.MostrarBackOfficeAdmin);
        Assert.True(vm.MostrarVistaPos);

        // Si se vuelve a desactivar Modo Cajero, retorna inmediatamente al Back-Office
        vm.AdminModoCajero = false;
        Assert.True(vm.MostrarBackOfficeAdmin);
        Assert.False(vm.MostrarVistaPos);

        // SUPERVISOR arranca en su Panel Operativo de Turno y puede pasar al POS en 1 clic SIN necesitar AdminModoCajero
        vm.EsAdmin = false;
        vm.EsSupervisor = true;
        vm.AdminModoCajero = false;
        Assert.False(vm.MostrarBackOfficeAdmin);
        Assert.True(vm.MostrarBackOfficeSupervisor);
        Assert.True(vm.MostrarBackOfficeShell);
        Assert.False(vm.MostrarVistaPos);
        Assert.True(vm.PuedeAbrirPosDesdeBackOffice);
        Assert.False(vm.MostrarAvisoModoCajeroOffAdmin);

        vm.EntrarAlPosComoAdminCommand.Execute(null);
        Assert.False(vm.MostrarBackOfficeShell);
        Assert.True(vm.MostrarVistaPos);

        // CAJERO siempre opera directo en la vista POS
        vm.EsSupervisor = false;
        Assert.False(vm.MostrarBackOfficeShell);
        Assert.True(vm.MostrarVistaPos);
    }

    [Fact]
    public async Task DashboardRepository_ResumenOperativoSupervisor_RetornaMetricasDePisoEnPostgres()
    {
        await using var ds = NpgsqlDataSource.Create(_db.ConnectionString);
        var repo = new DashboardRepository(ds);
        var op = await repo.ObtenerResumenOperativoAsync(1);
        Assert.True(op.CajasAbiertas >= 0);
        Assert.True(op.StockBajo >= 0);
        Assert.True(op.LotesPorVencer >= 0);
        Assert.True(op.LotesVencidos >= 0);
        Assert.True(op.ContracargosPendientes >= 0);
        Assert.InRange(op.DiasAlerta, 1, 365);
    }
}
