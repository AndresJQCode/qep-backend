using Modules.Notifications.Application;
using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-22 §2 (tarjeta 641): Projects escribe el hito por fecha listo para cobrar en el outbox con
/// <see cref="ProjectsEventNames.MilestoneDue"/> y la campana de Notifications lo lee por nombre con
/// <see cref="ProjectMilestoneEvents.Due"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia en una sola,
/// quien administra los cobros deja de enterarse sin error en ningún lado. Este proyecto ve los dos módulos.
/// </summary>
public sealed class ProjectMilestoneEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectsEventNames.MilestoneDue, ProjectMilestoneEvents.Due);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "projects.milestone.due.v1";

        Assert.Equal(contract, ProjectsEventNames.MilestoneDue);
        Assert.Equal(contract, ProjectMilestoneEvents.Due);
    }
}
