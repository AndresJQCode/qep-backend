using Modules.Projects.Domain;
using Modules.Quotations.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 de precio: el líder congela en la cotización la tarifa de cada rol de la configuración de Proyectos, y los dos módulos
/// no se ven. El tope de la tarifa repite el del rol; si uno cambia solo, una tarifa válida en Configuración dejaría de caber en la
/// cotización.
/// </summary>
public sealed class ProjectPricingLimitsParityTests
{
    [Fact]
    public void MaxHourlyRateMatchesTheRole()
    {
        Assert.Equal(ProjectRole.MaxHourlyRate, ProjectPricingLimits.MaxHourlyRate);
    }
}
