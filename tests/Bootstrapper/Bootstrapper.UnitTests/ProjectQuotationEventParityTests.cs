using Modules.Notifications.Application;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: Quotations escribe el evento de «Pasar a precio» en el outbox con
/// <see cref="ProjectQuotationEventNames.ScopeSubmitted"/> y la campanita de Notifications lo lee por nombre con
/// <see cref="ProjectQuotationEvents.ScopeSubmitted"/>: son dos copias, porque ningún módulo referencia al otro. Si el nombre cambia
/// en una sola, el líder deja de enterarse sin error en ningún lado. Este proyecto ve los dos módulos.
/// </summary>
public sealed class ProjectQuotationEventParityTests
{
    [Fact]
    public void TheProducerAndTheBellUseTheSameEventName() =>
        Assert.Equal(ProjectQuotationEventNames.ScopeSubmitted, ProjectQuotationEvents.ScopeSubmitted);

    // El nombre del contrato, literal: un cambio en las dos copias a la vez también tiene que ser deliberado.
    [Fact]
    public void BothCopiesAreTheNameInTheEventContract()
    {
        const string contract = "quotations.project-quotation.scope-submitted.v1";

        Assert.Equal(contract, ProjectQuotationEventNames.ScopeSubmitted);
        Assert.Equal(contract, ProjectQuotationEvents.ScopeSubmitted);
    }

    // Spec 792: la respuesta del cliente. Las dos copias y el nombre literal.
    [Fact]
    public void TheClientResponseEventHasOneName()
    {
        const string contract = "quotations.project-quotation.client-responded.v1";

        Assert.Equal(contract, ProjectQuotationEventNames.ClientResponded);
        Assert.Equal(contract, ProjectQuotationEvents.ClientResponded);
    }

    // Spec 796: los dos avisos de seguimiento. Las dos copias de cada nombre contra el literal.
    [Fact]
    public void TheFollowUpEventsHaveOneName()
    {
        const string awaitingReply = "quotations.project-quotation.awaiting-reply.v1";
        const string expiring = "quotations.project-quotation.expiring.v1";

        Assert.Equal(awaitingReply, ProjectQuotationEventNames.AwaitingReply);
        Assert.Equal(awaitingReply, ProjectQuotationEvents.AwaitingReply);
        Assert.Equal(expiring, ProjectQuotationEventNames.Expiring);
        Assert.Equal(expiring, ProjectQuotationEvents.Expiring);
    }
}
