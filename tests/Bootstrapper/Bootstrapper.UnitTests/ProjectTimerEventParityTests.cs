using Modules.Notifications.Application;
using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-20 §2 (Proyectos, rebanada 8): Projects escribe el aviso del cronómetro de 8 horas en el outbox con
/// <see cref="ProjectsEventNames.TimerRunningLong"/> y la campana de Notifications lo lee por nombre con
/// <see cref="ProjectTimerEvents.RunningLong"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia en una sola,
/// el dueño deja de enterarse sin error en ningún lado. Este proyecto ve los dos módulos.
/// </summary>
public sealed class ProjectTimerEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectsEventNames.TimerRunningLong, ProjectTimerEvents.RunningLong);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "projects.timer.running-long.v1";

        Assert.Equal(contract, ProjectsEventNames.TimerRunningLong);
        Assert.Equal(contract, ProjectTimerEvents.RunningLong);
    }
}
