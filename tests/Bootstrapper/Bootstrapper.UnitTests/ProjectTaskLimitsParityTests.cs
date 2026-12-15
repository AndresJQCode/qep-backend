using Modules.Quotations.Domain;
using Modules.Support.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: la cotización valida el título y el detalle de una tarea con sus propios topes
/// (<see cref="ProjectTaskLimits"/>) porque no referencia a Soporte, que es quien la guarda. Si Soporte cambia los suyos y la
/// cotización no, una tarea válida aquí sería rechazada allá. Este proyecto ve los dos módulos.
/// </summary>
public sealed class ProjectTaskLimitsParityTests
{
    [Fact]
    public void TitleAndDetailMatchSupport()
    {
        Assert.Equal(SupportTicket.SubjectMaxLength, ProjectTaskLimits.TitleMaxLength);
        Assert.Equal(SupportTicket.DescriptionMaxLength, ProjectTaskLimits.DetailMaxLength);
    }
}
