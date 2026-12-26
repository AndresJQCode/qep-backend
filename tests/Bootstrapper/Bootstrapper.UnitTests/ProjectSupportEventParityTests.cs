using Modules.Notifications.Application;
using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 806: Projects escribe el plazo de soporte que está por vencer con <see cref="ProjectsEventNames.SupportEnding"/> y la campana lo
/// lee con <see cref="ProjectSupportEvents.Ending"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia en una sola,
/// el responsable deja de enterarse sin error en ningún lado.
/// </summary>
public sealed class ProjectSupportEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectsEventNames.SupportEnding, ProjectSupportEvents.Ending);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "projects.support.ending.v1";

        Assert.Equal(contract, ProjectsEventNames.SupportEnding);
        Assert.Equal(contract, ProjectSupportEvents.Ending);
    }
}
