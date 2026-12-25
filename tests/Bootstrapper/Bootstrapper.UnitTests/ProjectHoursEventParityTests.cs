using Modules.Notifications.Application;
using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 790: Projects escribe el cruce de un umbral de horas con <see cref="ProjectsEventNames.HoursThresholdReached"/> y la campana lo
/// lee con <see cref="ProjectHoursEvents.ThresholdReached"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia en
/// una sola, el responsable deja de enterarse sin error en ningún lado.
/// </summary>
public sealed class ProjectHoursEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectsEventNames.HoursThresholdReached, ProjectHoursEvents.ThresholdReached);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "projects.hours.threshold-reached.v1";

        Assert.Equal(contract, ProjectsEventNames.HoursThresholdReached);
        Assert.Equal(contract, ProjectHoursEvents.ThresholdReached);
    }
}
