using Modules.Quotations.Application;
using Modules.Support.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: Quotations publica en el outbox tres eventos de la cotización de proyecto y Soporte los consume por nombre con su
/// propia copia (<see cref="SupportSubscribedEvents"/>); ningún módulo referencia al otro. Si el nombre cambia en una sola copia, la tarea
/// de estimación deja de moverse sin error en ningún lado. Este proyecto ve los dos módulos. Cada nombre se amarra además al literal del
/// contrato, para que un cambio en las dos copias a la vez también sea deliberado.
/// </summary>
public sealed class ProjectQuotationTaskEventsParityTests
{
    [Fact]
    public void SupportConsumesTheNamesQuotationsPublishes()
    {
        Assert.Equal(ProjectQuotationEventNames.EstimationStarted, SupportSubscribedEvents.EstimationStarted);
        Assert.Equal(ProjectQuotationEventNames.ScopeSubmitted, SupportSubscribedEvents.ScopeSubmitted);
        Assert.Equal(ProjectQuotationEventNames.ReturnedToEstimation, SupportSubscribedEvents.ReturnedToEstimation);
    }

    [Fact]
    public void TheNamesAreTheOnesInTheEventContract()
    {
        Assert.Equal("quotations.project-quotation.estimation-started.v1", ProjectQuotationEventNames.EstimationStarted);
        Assert.Equal("quotations.project-quotation.scope-submitted.v1", ProjectQuotationEventNames.ScopeSubmitted);
        Assert.Equal("quotations.project-quotation.returned-to-estimation.v1", ProjectQuotationEventNames.ReturnedToEstimation);
        Assert.Equal("quotations.project-quotation.estimation-started.v1", SupportSubscribedEvents.EstimationStarted);
        Assert.Equal("quotations.project-quotation.scope-submitted.v1", SupportSubscribedEvents.ScopeSubmitted);
        Assert.Equal("quotations.project-quotation.returned-to-estimation.v1", SupportSubscribedEvents.ReturnedToEstimation);
    }

    /// <summary>La otra dirección: Quotations consume el evento con que Soporte suelta a un responsable (<c>QuotationsSubscribedEvents</c>) y
    /// compara la razón por su texto. Se amarra contra el nombre del productor y contra el literal del contrato.</summary>
    [Fact]
    public void QuotationsConsumesTheReleaseSupportPublishes()
    {
        Assert.Equal(SupportIntegrationEventNames.AssigneeReleased, QuotationsSubscribedEvents.SupportAssigneeReleased);
        Assert.Equal("support.ticket.assignee-released.v1", SupportIntegrationEventNames.AssigneeReleased);
        Assert.Equal("support.ticket.assignee-released.v1", QuotationsSubscribedEvents.SupportAssigneeReleased);
        Assert.Equal(SupportAssigneeReleaseReasons.Reassigned, QuotationsSubscribedEvents.SupportReassignedReason);
        Assert.Equal("Reassigned", QuotationsSubscribedEvents.SupportReassignedReason);
    }
}
