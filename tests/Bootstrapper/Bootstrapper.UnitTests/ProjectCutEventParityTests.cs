using Modules.Notifications.Application;
using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-23 §2.9 (tarjeta 653): Projects escribe el borrador del corte en el outbox con <see cref="ProjectsEventNames.CutReady"/> y
/// la campana de Notifications lo lee por nombre con <see cref="ProjectCutEvents.Ready"/>: son dos copias, porque ningún módulo referencia
/// al otro. Si el nombre cambia en una sola, quien administra los cobros deja de enterarse sin error en ningún lado. Este proyecto ve los
/// dos módulos.
/// </summary>
public sealed class ProjectCutEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectsEventNames.CutReady, ProjectCutEvents.Ready);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "projects.billing-cut.ready.v1";

        Assert.Equal(contract, ProjectsEventNames.CutReady);
        Assert.Equal(contract, ProjectCutEvents.Ready);
    }
}
