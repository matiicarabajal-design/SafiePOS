using System.Text.RegularExpressions;
using SupermercadoERP.Desktop.Services;
using Xunit;

namespace SupermercadoERP.Tests;

public class GuidedTourTests
{
    [Theory]
    [InlineData(TourRol.Cajero)]
    [InlineData(TourRol.Supervisor)]
    [InlineData(TourRol.Admin)]
    public void RecorridoPorRol_TienePasosValidosYTargetsExistenEnMainWindow(TourRol rol)
    {
        var pasos = GuidedTourService.ObtenerPasos(rol);
        Assert.Equal(8, pasos.Count);
        Assert.Equal(pasos.Count, pasos.Select(p => p.Id).Distinct().Count());

        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var axaml = File.ReadAllText(Path.Combine(repoRoot, "SupermercadoERP.Desktop", "Views", "MainWindow.axaml"));
        var nombresXaml = Regex.Matches(axaml, "x:Name=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var paso in pasos)
        {
            Assert.False(string.IsNullOrWhiteSpace(paso.Titulo));
            Assert.False(string.IsNullOrWhiteSpace(paso.Descripcion));
            Assert.Contains(paso.TargetControlName, nombresXaml);

            if (!string.IsNullOrWhiteSpace(paso.FallbackControlName))
                Assert.Contains(paso.FallbackControlName, nombresXaml);

            if (paso.EsInteractivo)
            {
                Assert.False(string.IsNullOrWhiteSpace(paso.AccionEsperada));
                Assert.False(string.IsNullOrWhiteSpace(paso.PromptAccion));
                Assert.False(string.IsNullOrWhiteSpace(paso.FeedbackAlCompletar));
            }
        }
    }

    [Fact]
    public void PersistenciaGuia_RegistraPorUsuarioYPermiteReiniciar()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"guia_test_{Guid.NewGuid():N}.json");
        try
        {
            Assert.False(GuidedTourService.HaCompletadoGuia("cajero1", tmp));
            Assert.False(GuidedTourService.HaCompletadoGuia("admin", tmp));

            GuidedTourService.MarcarCompletada("Cajero1", tmp);
            Assert.True(GuidedTourService.HaCompletadoGuia("cajero1", tmp));
            Assert.True(GuidedTourService.HaCompletadoGuia("CAJERO1", tmp));
            Assert.False(GuidedTourService.HaCompletadoGuia("admin", tmp));

            GuidedTourService.ReiniciarParaUsuario("cajero1", tmp);
            Assert.False(GuidedTourService.HaCompletadoGuia("cajero1", tmp));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void RecorridosActualizados_IncluyenDashboardInteractivoAuditoriaContracargosYContingenciaNc()
    {
        var adminSteps = GuidedTourService.ObtenerPasos(TourRol.Admin);
        var supSteps = GuidedTourService.ObtenerPasos(TourRol.Supervisor);

        var dashStep = Assert.Single(adminSteps, s => s.Id == "admin_1_dashboard");
        Assert.Contains("clickeables", dashStep.Descripcion, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Auditoría y Antifraude", dashStep.Descripcion, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Back-Office", dashStep.Descripcion, StringComparison.OrdinalIgnoreCase);

        var configStep = Assert.Single(adminSteps, s => s.Id == "admin_3_config");
        Assert.Contains("Modo Cajero", configStep.Descripcion, StringComparison.OrdinalIgnoreCase);

        var fiscalStep = Assert.Single(adminSteps, s => s.Id == "admin_4_fiscal");
        Assert.Contains("Notas de Crédito", fiscalStep.Descripcion, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Examinar", fiscalStep.Descripcion, StringComparison.OrdinalIgnoreCase);

        var ventasAdmin = Assert.Single(adminSteps, s => s.Id == "admin_6_ventas");
        Assert.Contains("Contracargos", ventasAdmin.Descripcion, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("paginación", ventasAdmin.Descripcion, StringComparison.OrdinalIgnoreCase);

        var promosAdmin = Assert.Single(adminSteps, s => s.Id == "admin_5_promos");
        Assert.Contains("Mix & Match", promosAdmin.Descripcion, StringComparison.OrdinalIgnoreCase);

        var cajeroSteps = GuidedTourService.ObtenerPasos(TourRol.Cajero);
        var cajeroHeader = Assert.Single(cajeroSteps, s => s.Id == "cajero_1_header");
        Assert.Contains("Modo Offline", cajeroHeader.Descripcion, StringComparison.OrdinalIgnoreCase);

        var ventasSup = Assert.Single(supSteps, s => s.Id == "sup_3_ventas");
        Assert.Contains("Contracargos", ventasSup.Descripcion, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("paginación", ventasSup.Descripcion, StringComparison.OrdinalIgnoreCase);
    }
}
