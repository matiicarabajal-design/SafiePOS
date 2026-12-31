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
}
