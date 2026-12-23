using Modules.Pipeline.Application;
using Modules.Pipeline.Domain;

namespace Modules.Pipeline.UnitTests;

/// <summary>Spec 2026-10-13 §4.4, D17, D18 y D25–D28: lo que cada evento de Quotations le hace al negocio. El resultado no
/// depende del orden de llegada (D25) y un evento repetido no duplica nada.</summary>
public sealed class QuotationEventApplierTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Later = ApplierBed.Now.AddHours(1);

    [Fact]
    public async Task ASentWithoutOpenDealsCreatesAQuotationDealInTheQuotationStage()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();

        Assert.True(await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct));

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((DealSource.Quotation, bed.AdvisorId, "COT-0001", clientId), (deal.Source, deal.OwnerMemberId, deal.Title, deal.CustomerId));
        Assert.Equal((bed.Stage("Cotizado").Id, (Guid?)quotationId, (decimal?)1_000m, "COP"), (deal.StageId, deal.PrimaryQuotationId, deal.Amount, deal.Currency));
        Assert.Equal((Guid?)deal.Id, Assert.Single(bed.Quotations.Items).DealId);
        Assert.Equal(
            [PipelineAuditActions.DealCreated, PipelineAuditActions.QuotationLinked, PipelineAuditActions.PrimaryQuotationSet, PipelineAuditActions.DealMoved],
            bed.Audit.Entries.Select(entry => entry.Action));
        Assert.All(bed.Audit.Entries, entry => Assert.True(entry.BySystem));
        bed.Deals.Flush();
        Assert.All(bed.Deals.History, row => Assert.Equal(ActorKind.System, row.ActorKind));
    }

    [Fact]
    public async Task ASentWithExactlyOneOpenDealLinksAndAdvancesIt()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var deal = bed.OpenDeal(clientId);
        var quotationId = Guid.CreateVersion7();

        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 2_000m, "USD"), Later, Ct);

        Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Stage("Cotizado").Id, (Guid?)quotationId, (decimal?)2_000m, "USD"), (deal.StageId, deal.PrimaryQuotationId, deal.Amount, deal.Currency));
    }

    [Fact]
    public async Task ASentWithSeveralOpenDealsLeavesItUnlinked()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var first = bed.OpenDeal(clientId, "Uno");
        var second = bed.OpenDeal(clientId, "Dos");

        await bed.Applier.ApplySentAsync(bed.Fact(clientId, Guid.CreateVersion7()), Later, Ct);

        Assert.Null(Assert.Single(bed.Quotations.Items).DealId);
        Assert.Equal((1L, 1L), (first.Version, second.Version));
        Assert.Empty(bed.Audit.Entries);
    }

    [Fact]
    public async Task AnAlreadyLinkedQuotationKeepsItsDealEvenWithOtherOpenDeals()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);
        var linked = Assert.Single(bed.Deals.Items);
        bed.OpenDeal(clientId, "Otro");

        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_200m), Later.AddHours(1), Ct);

        Assert.Equal((Guid?)linked.Id, Assert.Single(bed.Quotations.Items).DealId);
        Assert.Equal((decimal?)1_200m, linked.Amount);
    }

    // D17: la máquina nunca le deshace al asesor una decisión.
    [Fact]
    public async Task AnAdvanceNeverGoesBackwards()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var deal = bed.OpenDeal(clientId);
        deal.MoveTo(bed.Pipeline, bed.Stage("Negociación").Id, DealActor.ForUser(bed.AdvisorId), ApplierBed.Now);

        await bed.Applier.ApplySentAsync(bed.Fact(clientId, Guid.CreateVersion7()), Later, Ct);

        Assert.Equal(bed.Stage("Negociación").Id, deal.StageId);
    }

    // D18 y D26: el monto sigue a la principal en el reenvío; otra cotización del mismo negocio no lo mueve.
    [Fact]
    public async Task OnlyThePrimaryMovesTheAmount()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var primary = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, primary, 1_000m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);

        await bed.Applier.ApplySentAsync(bed.Fact(clientId, Guid.CreateVersion7(), 9_999m), Later, Ct);
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, primary, 1_300m), Later, Ct);

        Assert.Equal(((Guid?)primary, (decimal?)1_300m), (deal.PrimaryQuotationId, deal.Amount));
        Assert.Equal(2, bed.Quotations.Items.Count(quotation => quotation.DealId == deal.Id));
    }

    [Fact]
    public async Task AConvertedPrimaryWinsTheDeal()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);

        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, 1_100m, orderId: Guid.CreateVersion7()), Later.AddDays(1), Ct);

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (decimal?)1_100m), (deal.StageId, deal.Amount));
        Assert.Equal(DealQuotationStatus.Converted, Assert.Single(bed.Quotations.Items).Status);
    }

    // Review Focus 1 y D25: convertida desde Draft, o el sent esperando su reintento.
    [Fact]
    public async Task ConvertedWithoutSentCreatesTheDealAndWinsIt()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();

        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, 1_000m, orderId: Guid.CreateVersion7()), Later, Ct);

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (Guid?)quotationId, true), (deal.StageId, deal.PrimaryQuotationId, deal.IsClosed));
        bed.Deals.Flush();
        Assert.Equal([bed.Pipeline.FirstOpenStage.Id, bed.Pipeline.WonStage.Id], bed.Deals.History.Select(row => row.ToStageId));
    }

    [Fact]
    public async Task ARepeatedConvertedChangesNothing()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var fact = bed.Fact(clientId, quotationId, 1_000m, orderId: Guid.CreateVersion7());
        await bed.Applier.ApplyConvertedAsync(fact, Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var version = deal.Version;
        bed.Deals.Flush();

        await bed.Applier.ApplyConvertedAsync(fact, Later.AddMinutes(1), Ct);
        bed.Deals.Flush();

        Assert.Single(bed.Deals.Items);
        Assert.Equal(version, deal.Version);
        Assert.Equal(2, bed.Deals.History.Count);
    }

    // Un sent que llega después del converted (reintento) no toca nada: Converted es terminal para sent. Ni la etapa, ni el monto
    // del negocio ganado, ni el enlace, aunque el sent viejo traiga otro total u otro cliente.
    [Fact]
    public async Task ALateSentAfterTheConvertedChangesNothing()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var staleClientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, 1_000m, orderId: Guid.CreateVersion7()), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var version = deal.Version;

        Assert.True(await bed.Applier.ApplySentAsync(bed.Fact(staleClientId, quotationId, 7_777m), Later.AddMinutes(1), Ct));

        Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (decimal?)1_000m, (Guid?)quotationId, version), (deal.StageId, deal.Amount, deal.PrimaryQuotationId, deal.Version));
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Converted, (Guid?)deal.Id, clientId), (snapshot.Status, snapshot.DealId, snapshot.CustomerId));
        Assert.DoesNotContain(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.QuotationUnlinked);
    }

    // Spec 2026-12-15 de aprobación (CA-3): el cliente aprobó una cotización de proyecto. Gana el negocio igual que converted, pero no
    // hay pedido: la foto queda Approved y sin OrderId.
    [Fact]
    public async Task AnApprovedProjectWinsItsDealWithoutAnOrder()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);

        Assert.True(await bed.Applier.ApplyApprovedAsync(bed.Fact(clientId, quotationId, 1_100m), Later.AddDays(1), Ct));

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (decimal?)1_100m, true), (deal.StageId, deal.Amount, deal.IsClosed));
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Approved, (Guid?)null, (Guid?)deal.Id), (snapshot.Status, snapshot.OrderId, snapshot.DealId));
        Assert.Contains(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealWon && entry.BySystem);
    }

    // Aprobada desde «lista» sin enviar: no hubo sent. Crea la foto y el negocio (de origen cotización) y lo gana.
    [Fact]
    public async Task AnApprovalWithoutASnapshotCreatesAndWins()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();

        await bed.Applier.ApplyApprovedAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal(
            (DealSource.Quotation, bed.Pipeline.WonStage.Id, (Guid?)quotationId, true),
            (deal.Source, deal.StageId, deal.PrimaryQuotationId, deal.IsClosed));
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Approved, (Guid?)null, (Guid?)deal.Id), (snapshot.Status, snapshot.OrderId, snapshot.DealId));
        Assert.Equal(
            [PipelineAuditActions.DealCreated, PipelineAuditActions.QuotationLinked, PipelineAuditActions.PrimaryQuotationSet, PipelineAuditActions.DealWon],
            bed.Audit.Entries.Select(entry => entry.Action));
    }

    // Approved es terminal para sent, como Converted: un sent tardío no pisa el monto, la etapa ni la foto.
    [Fact]
    public async Task ALateSentDoesNotUndoAnApproval()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplyApprovedAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var version = deal.Version;

        Assert.True(await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 7_777m), Later.AddMinutes(1), Ct));

        Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (decimal?)1_000m, version), (deal.StageId, deal.Amount, deal.Version));
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Approved, 1_000m), (snapshot.Status, snapshot.Total));
    }

    [Fact]
    public async Task ARepeatedApprovalChangesNothing()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var fact = bed.Fact(clientId, quotationId, 1_000m);
        await bed.Applier.ApplyApprovedAsync(fact, Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var version = deal.Version;
        bed.Deals.Flush();

        await bed.Applier.ApplyApprovedAsync(fact, Later.AddMinutes(1), Ct);
        bed.Deals.Flush();

        Assert.Single(bed.Deals.Items);
        Assert.Equal(version, deal.Version);
        Assert.Equal(2, bed.Deals.History.Count);
        Assert.Single(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealWon);
    }

    // Un approved reentregado es el mismo hecho, no una aprobación nueva: no pisa la decisión de quien reabrió el negocio a mano.
    [Fact]
    public async Task ARepeatedApprovalDoesNotWinADealReopenedByHand()
    {
        var bed = new ApplierBed();
        var fact = bed.Fact(Guid.CreateVersion7(), Guid.CreateVersion7(), 1_000m);
        await bed.Applier.ApplyApprovedAsync(fact, Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        bed.Deals.Flush();
        deal.Reopen(bed.Pipeline, null, DealActor.ForUser(Guid.CreateVersion7()), Later.AddMinutes(1));
        var stageId = deal.StageId;
        var version = deal.Version;
        bed.Deals.Flush();

        var applied = await bed.Applier.ApplyApprovedAsync(fact, Later.AddMinutes(2), Ct);

        Assert.True(applied);
        Assert.Equal((false, stageId, version), (deal.IsClosed, deal.StageId, deal.Version));
        Assert.Single(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealWon);
    }

    [Fact]
    public async Task AConvertedNonPrimaryDoesNotWin()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, Guid.CreateVersion7()), Later, Ct);
        var other = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, other), Later, Ct);

        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, other, orderId: Guid.CreateVersion7()), Later.AddDays(1), Ct);

        Assert.False(Assert.Single(bed.Deals.Items).IsClosed);
    }

    // D27: la cotización cambió de cliente; el negocio viejo pierde la principal y conserva el monto.
    [Fact]
    public async Task AChangedClientUnlinksAndRelinksToTheNewCustomer()
    {
        var bed = new ApplierBed();
        var oldClient = Guid.CreateVersion7();
        var newClient = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(oldClient, quotationId, 1_000m), Later, Ct);
        var oldDeal = Assert.Single(bed.Deals.Items);

        await bed.Applier.ApplySentAsync(bed.Fact(newClient, quotationId, 1_500m), Later.AddDays(1), Ct);

        Assert.Equal(((Guid?)null, (decimal?)1_000m, false), (oldDeal.PrimaryQuotationId, oldDeal.Amount, oldDeal.IsClosed));
        var newDeal = Assert.Single(bed.Deals.Items, deal => deal.CustomerId == newClient);
        Assert.Equal(((Guid?)quotationId, (decimal?)1_500m), (newDeal.PrimaryQuotationId, newDeal.Amount));
        Assert.Equal((Guid?)newDeal.Id, Assert.Single(bed.Quotations.Items).DealId);
        Assert.Contains(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.QuotationUnlinked && entry.ResourceId == oldDeal.Id);
    }

    // §4.4: el pedido anulado reabre el negocio ganado por esa cotización, a la última etapa abierta (D15).
    [Fact]
    public async Task ACancelledOrderReopensTheDealWonByThatQuotation()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId), Later, Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: orderId), Later.AddDays(1), Ct);
        bed.Deals.Flush();

        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, orderId, quotationId, "Quotation"), Later.AddDays(2), Ct);

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((bed.Stage("Cotizado").Id, false), (deal.StageId, deal.IsClosed));
        Assert.NotNull(Assert.Single(bed.Quotations.Items).OrderCancelledAt);
    }

    // Reintento o entrega desordenada: el converted llega DESPUÉS del order.cancelled. No borra la anulación ni vuelve a ganar el
    // negocio que ya se reabrió; si no, un pedido anulado dejaría el negocio ganado para siempre.
    [Fact]
    public async Task AConvertedArrivingAfterTheCancellationKeepsItAndDoesNotWinAgain()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        var converted = bed.Fact(clientId, quotationId, orderId: orderId);
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId), Later, Ct);
        await bed.Applier.ApplyConvertedAsync(converted, Later.AddDays(1), Ct);
        bed.Deals.Flush();
        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, orderId, quotationId, "Quotation"), Later.AddDays(2), Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var snapshot = Assert.Single(bed.Quotations.Items);
        var cancelledAt = snapshot.OrderCancelledAt;
        Assert.NotNull(cancelledAt);
        Assert.False(deal.IsClosed);
        var version = deal.Version;

        await bed.Applier.ApplyConvertedAsync(converted, Later.AddDays(3), Ct);

        Assert.Equal(cancelledAt, snapshot.OrderCancelledAt);
        Assert.Equal((orderId, DealQuotationStatus.Converted), ((Guid)snapshot.OrderId!, snapshot.Status));
        Assert.Equal((false, version), (deal.IsClosed, deal.Version));
    }

    // Un converted con un pedido NUEVO borra la anulación del anterior (Refresh): la cotización se volvió a convertir y el negocio gana otra vez.
    [Fact]
    public async Task AConvertedWithANewOrderAfterTheCancellationWinsAgain()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderX = Guid.CreateVersion7();
        var orderY = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId), Later, Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: orderX), Later.AddDays(1), Ct);
        bed.Deals.Flush();
        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, orderX, quotationId, "Quotation"), Later.AddDays(2), Ct);
        var deal = Assert.Single(bed.Deals.Items);
        Assert.False(deal.IsClosed);

        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: orderY), Later.AddDays(3), Ct);

        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Null(snapshot.OrderCancelledAt);
        Assert.True(deal.IsClosed);
    }

    // Orden (a): el order.cancelled del pedido X llega ANTES que su converted. La anulación adopta X; el converted de X es "el mismo
    // pedido", no una conversión nueva: no borra la anulación ni gana el negocio por un pedido anulado.
    [Fact]
    public async Task ACancellationBeforeItsConvertedKeepsTheCancellationAndDoesNotWin()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId), Later, Ct);
        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, orderId, quotationId, "Quotation"), Later.AddDays(1), Ct);

        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: orderId), Later.AddDays(2), Ct);

        var deal = Assert.Single(bed.Deals.Items);
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((false, (DateTimeOffset?)Later.AddDays(1)), (deal.IsClosed, snapshot.OrderCancelledAt));
        Assert.Equal((orderId, DealQuotationStatus.Converted), ((Guid)snapshot.OrderId!, snapshot.Status));
        Assert.DoesNotContain(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealWon);
    }

    // Orden (b): un order.cancelled viejo del pedido X llega cuando el vigente ya es Y. No marca la foto ni reabre el negocio.
    [Fact]
    public async Task AStaleCancellationOfAReplacedOrderChangesNothing()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var oldOrder = Guid.CreateVersion7();
        var currentOrder = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId), Later, Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: oldOrder), Later.AddDays(1), Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, orderId: currentOrder), Later.AddDays(2), Ct);
        bed.Deals.Flush();
        var deal = Assert.Single(bed.Deals.Items);
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((bed.Pipeline.WonStage.Id, (Guid?)currentOrder), (deal.StageId, snapshot.OrderId));
        var version = deal.Version;

        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, oldOrder, quotationId, "Quotation"), Later.AddDays(3), Ct);

        Assert.Equal((bed.Pipeline.WonStage.Id, true, version), (deal.StageId, deal.IsClosed, deal.Version));
        Assert.Null(snapshot.OrderCancelledAt);
        Assert.DoesNotContain(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealReopened);
    }

    // §4.4: sólo reabre el pedido de la cotización que ganó (la principal). Otra cotización del MISMO negocio ganado, convertida y
    // con su pedido anulado, deja el negocio en Ganado y sólo marca su foto. La precondición se afirma: sin ella la prueba no
    // distinguiría un aplicador que mira la principal de uno que reabre cualquier negocio enlazado.
    [Fact]
    public async Task ACancelledOrderOfAQuotationThatDidNotWinReopensNothing()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var winner = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var otherOrder = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, winner), Later, Ct);
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, other), Later, Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, winner, orderId: Guid.CreateVersion7()), Later.AddDays(1), Ct);
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, other, orderId: otherOrder), Later.AddDays(1), Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var otherSnapshot = Assert.Single(bed.Quotations.Items, quotation => quotation.QuotationId == other);
        Assert.Equal(((Guid?)winner, (Guid?)deal.Id, bed.Pipeline.WonStage.Id), (deal.PrimaryQuotationId, otherSnapshot.DealId, deal.StageId));
        var version = deal.Version;

        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, otherOrder, other, "Quotation"), Later.AddDays(2), Ct);

        Assert.Equal((bed.Pipeline.WonStage.Id, true, version), (deal.StageId, deal.IsClosed, deal.Version));
        Assert.NotNull(otherSnapshot.OrderCancelledAt);
        Assert.DoesNotContain(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.DealReopened);
    }

    // P12: sin la capacidad, procesado sin efecto.
    [Fact]
    public async Task ATenantWithoutTheCapabilityIsIgnored()
    {
        var bed = new ApplierBed();
        bed.Modules.PipelineEnabled = false;

        Assert.False(await bed.Applier.ApplySentAsync(bed.Fact(Guid.CreateVersion7(), Guid.CreateVersion7()), Later, Ct));

        Assert.Empty(bed.Deals.Items);
        Assert.Empty(bed.Quotations.Items);
    }

    [Fact]
    public async Task AnOrderWithoutQuotationAndNoOpenDealCreatesAWonDeal()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();

        Assert.True(await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(clientId, orderId, 500m, "Shopify"), Later, Ct));

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal((DealSource.Order, bed.AdvisorId, clientId, bed.Pipeline.WonStage.Id, (decimal?)500m), (deal.Source, deal.OwnerMemberId, deal.CustomerId, deal.StageId, deal.Amount));
        Assert.Equal((Guid?)deal.Id, Assert.Single(bed.Orders.Items).DealId);
        Assert.Equal([PipelineAuditActions.DealCreated, PipelineAuditActions.OrderLinked, PipelineAuditActions.DealWon], bed.Audit.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public async Task AnOrderWithoutQuotationWinsTheOnlyOpenDeal()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var deal = bed.OpenDeal(clientId);

        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(clientId, Guid.CreateVersion7(), 700m), Later, Ct);

        Assert.Single(bed.Deals.Items);
        Assert.Equal(bed.Pipeline.WonStage.Id, deal.StageId);
    }

    // Spec 2026-10-15 §7 (D-O8): con varios abiertos la foto queda suelta; ninguno se gana ni se crea otro.
    [Fact]
    public async Task AnOrderWithoutQuotationAndSeveralOpenDealsLeavesItUnlinked()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var first = bed.OpenDeal(clientId, "Uno");
        var second = bed.OpenDeal(clientId, "Dos");

        Assert.True(await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(clientId, Guid.CreateVersion7(), 700m), Later, Ct));

        Assert.Null(Assert.Single(bed.Orders.Items).DealId);
        Assert.Equal(2, bed.Deals.Items.Count);
        Assert.Equal((false, false), (first.IsClosed, second.IsClosed));
        Assert.Empty(bed.Audit.Entries);
    }

    [Fact]
    public async Task AnOrderWithAQuotationDoesNothing()
    {
        var bed = new ApplierBed();
        var fact = bed.OrderFact(Guid.CreateVersion7(), Guid.CreateVersion7(), 700m, "Quotation") with { QuotationId = Guid.CreateVersion7() };

        Assert.True(await bed.Applier.ApplyOrderCreatedAsync(fact, Later, Ct));

        Assert.Empty(bed.Deals.Items);
        Assert.Empty(bed.Orders.Items);
    }

    // Review Focus 5: un reintento del outbox no crea un segundo negocio.
    [Fact]
    public async Task ARepeatedOrderCreatedIsIdempotent()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var fact = bed.OrderFact(clientId, Guid.CreateVersion7(), 500m);
        await bed.Applier.ApplyOrderCreatedAsync(fact, Later, Ct);

        await bed.Applier.ApplyOrderCreatedAsync(fact, Later.AddMinutes(5), Ct);

        Assert.Single(bed.Deals.Items);
        Assert.Single(bed.Orders.Items);
    }

    [Fact]
    public async Task CancellingAnOrderWithoutQuotationReopensItsWonDeal()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(clientId, orderId, 500m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);

        await bed.Applier.ApplyOrderCancelledAsync(new OrderCancelledFact(bed.TenantId, orderId, null, "Manual"), Later.AddHours(1), Ct);

        Assert.NotEqual(bed.Pipeline.WonStage.Id, deal.StageId);
        Assert.NotNull(Assert.Single(bed.Orders.Items).CancelledAt);
    }

    // Spec 2026-10-24 §4 «lo que llega tarde»: un sent que estaba en vuelo con el cliente fusionado no le abre un negocio a él.
    [Fact]
    public async Task ASentOfAMergedCustomerOpensTheDealOnTheSurvivor()
    {
        var bed = new ApplierBed();
        var survivor = Guid.CreateVersion7();
        var merged = Guid.CreateVersion7();
        bed.Customers.Survivors[merged] = survivor;

        await bed.Applier.ApplySentAsync(bed.Fact(merged, Guid.CreateVersion7()), Later, Ct);

        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal(survivor, deal.CustomerId);
        Assert.Equal((survivor, (Guid?)deal.Id), (Assert.Single(bed.Quotations.Items).CustomerId, bed.Quotations.Items[0].DealId));
    }

    // La comparación del paso 2 (D27): la fusión ya movió negocio y foto al que quedó; un reintento con el id viejo no es «otro
    // cliente» y no desenlaza nada.
    [Fact]
    public async Task ALateSentWithTheMergedClientDoesNotUnlinkTheMovedDeal()
    {
        var bed = new ApplierBed();
        var survivor = Guid.CreateVersion7();
        var merged = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(survivor, quotationId, 1_000m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        bed.Audit.Entries.Clear();
        bed.Customers.Survivors[merged] = survivor;

        await bed.Applier.ApplySentAsync(bed.Fact(merged, quotationId, 1_200m), Later.AddHours(1), Ct);

        Assert.Single(bed.Deals.Items);
        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal(((Guid?)deal.Id, survivor), (snapshot.DealId, snapshot.CustomerId));
        Assert.Equal(((Guid?)quotationId, (decimal?)1_200m), (deal.PrimaryQuotationId, deal.Amount));
        Assert.DoesNotContain(bed.Audit.Entries, entry => entry.Action == PipelineAuditActions.QuotationUnlinked);
    }

    // F16: el order.created sin cotización también trae ClientId; el del fusionado gana el negocio abierto del que quedó.
    [Fact]
    public async Task AnOrderCreatedOfAMergedCustomerWinsTheSurvivorsDeal()
    {
        var bed = new ApplierBed();
        var survivor = Guid.CreateVersion7();
        var merged = Guid.CreateVersion7();
        var deal = bed.OpenDeal(survivor);
        bed.Customers.Survivors[merged] = survivor;

        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(merged, Guid.CreateVersion7(), 700m), Later, Ct);

        Assert.Same(deal, Assert.Single(bed.Deals.Items));
        Assert.Equal(bed.Pipeline.WonStage.Id, deal.StageId);
        var order = Assert.Single(bed.Orders.Items);
        Assert.Equal((survivor, (Guid?)deal.Id), (order.CustomerId, order.DealId));
    }

    // ---- Tarjeta 604: quotations.quotation.deleted.v1 quita el vínculo, una sola vez ----

    [Fact]
    public async Task ADeletedPrimaryQuotationLeavesItsDealWithoutIt()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, quotationId, 1_000m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        var stage = deal.StageId;
        bed.Audit.Entries.Clear();

        Assert.True(await bed.Applier.ApplyDeletedAsync(new QuotationDeletedFact(bed.TenantId, quotationId), Later.AddHours(1), Ct));

        Assert.Null(deal.PrimaryQuotationId);
        Assert.Equal(((decimal?)1_000m, stage), (deal.Amount, deal.StageId));
        Assert.Empty(bed.Quotations.Items);
        Assert.Equal(
            [(PipelineAuditActions.QuotationUnlinked, deal.Id, true)],
            bed.Audit.Entries);
    }

    [Fact]
    public async Task ADeletedSecondaryQuotationKeepsThePrimary()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var primary = Guid.CreateVersion7();
        var secondary = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, primary, 1_000m), Later, Ct);
        await bed.Applier.ApplySentAsync(bed.Fact(clientId, secondary, 2_000m), Later.AddMinutes(1), Ct);
        var deal = Assert.Single(bed.Deals.Items);
        Assert.Equal(2, bed.Quotations.Items.Count);

        await bed.Applier.ApplyDeletedAsync(new QuotationDeletedFact(bed.TenantId, secondary), Later.AddHours(1), Ct);

        Assert.Equal((Guid?)primary, deal.PrimaryQuotationId);
        Assert.Equal((decimal?)1_000m, deal.Amount);
        Assert.Equal(primary, Assert.Single(bed.Quotations.Items).QuotationId);
    }

    [Fact]
    public async Task ARepeatedDeletionChangesNothing()
    {
        var bed = new ApplierBed();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(Guid.CreateVersion7(), quotationId), Later, Ct);
        var fact = new QuotationDeletedFact(bed.TenantId, quotationId);
        await bed.Applier.ApplyDeletedAsync(fact, Later.AddHours(1), Ct);
        var auditAfterFirst = bed.Audit.Entries.Count;

        Assert.True(await bed.Applier.ApplyDeletedAsync(fact, Later.AddHours(2), Ct));

        Assert.Equal(auditAfterFirst, bed.Audit.Entries.Count);
        Assert.Empty(bed.Quotations.Items);
    }

    [Fact]
    public async Task ADeletionWithoutASnapshotDoesNothing()
    {
        var bed = new ApplierBed();

        Assert.True(await bed.Applier.ApplyDeletedAsync(
            new QuotationDeletedFact(bed.TenantId, Guid.CreateVersion7()), Later, Ct));

        Assert.Empty(bed.Audit.Entries);
        Assert.Empty(bed.Deals.Items);
    }

    [Fact]
    public async Task ADeletionInATenantWithoutPipelineHasNoEffect()
    {
        var bed = new ApplierBed();
        var quotationId = Guid.CreateVersion7();
        await bed.Applier.ApplySentAsync(bed.Fact(Guid.CreateVersion7(), quotationId), Later, Ct);
        bed.Modules.PipelineEnabled = false;

        Assert.False(await bed.Applier.ApplyDeletedAsync(new QuotationDeletedFact(bed.TenantId, quotationId), Later.AddHours(1), Ct));

        Assert.Single(bed.Quotations.Items);
        Assert.Equal((Guid?)quotationId, Assert.Single(bed.Deals.Items).PrimaryQuotationId);
    }

    // ---- Tarjeta 606: quotations.order.deleted.v1 suelta el pedido; el negocio no cambia de etapa ni de monto ----

    [Fact]
    public async Task ADeletedManualOrderLeavesItsDeal()
    {
        var bed = new ApplierBed();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(Guid.CreateVersion7(), orderId, 500m), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        bed.Audit.Entries.Clear();

        Assert.True(await bed.Applier.ApplyOrderDeletedAsync(new OrderDeletedFact(bed.TenantId, orderId, null), Later.AddHours(1), Ct));

        Assert.Empty(bed.Orders.Items);
        Assert.Equal(((decimal?)500m, bed.Pipeline.WonStage.Id), (deal.Amount, deal.StageId));
        Assert.Equal([(PipelineAuditActions.OrderUnlinked, deal.Id, true)], bed.Audit.Entries);
    }

    // Con varios negocios abiertos la foto quedó suelta: también se va, o seguiría ofreciéndose para enlazar.
    [Fact]
    public async Task ADeletedUnlinkedOrderIsNoLongerOffered()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        bed.OpenDeal(clientId, "Uno");
        bed.OpenDeal(clientId, "Dos");
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(clientId, orderId, 700m), Later, Ct);
        Assert.Single(bed.Orders.Items);

        await bed.Applier.ApplyOrderDeletedAsync(new OrderDeletedFact(bed.TenantId, orderId, null), Later.AddHours(1), Ct);

        Assert.Empty(bed.Orders.Items);
        Assert.Empty(bed.Audit.Entries);
    }

    [Fact]
    public async Task ADeletedOrderOfAQuotationClearsItFromTheDeal()
    {
        var bed = new ApplierBed();
        var clientId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyConvertedAsync(bed.Fact(clientId, quotationId, 1_000m, orderId: orderId), Later, Ct);
        var deal = Assert.Single(bed.Deals.Items);
        bed.Audit.Entries.Clear();

        Assert.True(await bed.Applier.ApplyOrderDeletedAsync(new OrderDeletedFact(bed.TenantId, orderId, quotationId), Later.AddHours(1), Ct));

        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Converted, (Guid?)deal.Id, (Guid?)null), (snapshot.Status, snapshot.DealId, snapshot.OrderId));
        Assert.Null(snapshot.OrderCancelledAt);
        Assert.Equal(((Guid?)quotationId, (decimal?)1_000m, bed.Pipeline.WonStage.Id), (deal.PrimaryQuotationId, deal.Amount, deal.StageId));
        Assert.Equal([(PipelineAuditActions.OrderUnlinked, deal.Id, true)], bed.Audit.Entries);
    }

    [Fact]
    public async Task ADeletionOfAnOrderThatIsNotTheCurrentOneChangesNothing()
    {
        var bed = new ApplierBed();
        var quotationId = Guid.CreateVersion7();
        var current = Guid.CreateVersion7();
        await bed.Applier.ApplyConvertedAsync(bed.Fact(Guid.CreateVersion7(), quotationId, orderId: current), Later, Ct);
        bed.Audit.Entries.Clear();

        Assert.True(await bed.Applier.ApplyOrderDeletedAsync(
            new OrderDeletedFact(bed.TenantId, Guid.CreateVersion7(), quotationId), Later.AddHours(1), Ct));

        Assert.Equal((Guid?)current, Assert.Single(bed.Quotations.Items).OrderId);
        Assert.Empty(bed.Audit.Entries);
    }

    [Fact]
    public async Task ARepeatedOrderDeletionChangesNothing()
    {
        var bed = new ApplierBed();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(Guid.CreateVersion7(), orderId, 500m), Later, Ct);
        var fact = new OrderDeletedFact(bed.TenantId, orderId, null);
        await bed.Applier.ApplyOrderDeletedAsync(fact, Later.AddHours(1), Ct);
        var auditAfterFirst = bed.Audit.Entries.Count;

        Assert.True(await bed.Applier.ApplyOrderDeletedAsync(fact, Later.AddHours(2), Ct));

        Assert.Equal(auditAfterFirst, bed.Audit.Entries.Count);
        Assert.Empty(bed.Orders.Items);
    }

    [Fact]
    public async Task AnOrderDeletionInATenantWithoutPipelineHasNoEffect()
    {
        var bed = new ApplierBed();
        var orderId = Guid.CreateVersion7();
        await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(Guid.CreateVersion7(), orderId, 500m), Later, Ct);
        bed.Modules.PipelineEnabled = false;

        Assert.False(await bed.Applier.ApplyOrderDeletedAsync(new OrderDeletedFact(bed.TenantId, orderId, null), Later.AddHours(1), Ct));

        Assert.Single(bed.Orders.Items);
    }

    // ---- Tarjeta 719: el pedido eliminado no vuelve a entrar por un created o un converted tardíos ----

    [Fact]
    public async Task ACreatedOfADeletedOrderDoesNothing()
    {
        var bed = new ApplierBed();
        var orderId = Guid.CreateVersion7();
        bed.Gate.Deleted.Add(orderId);

        Assert.True(await bed.Applier.ApplyOrderCreatedAsync(bed.OrderFact(Guid.CreateVersion7(), orderId, 500m), Later, Ct));

        Assert.Empty(bed.Orders.Items);
        Assert.Empty(bed.Deals.Items);
        Assert.Empty(bed.Audit.Entries);
        Assert.Equal([orderId], bed.Gate.Entered);
    }

    [Fact]
    public async Task AConvertedOfADeletedOrderWinsWithoutTheOrder()
    {
        var bed = new ApplierBed();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        bed.Gate.Deleted.Add(orderId);

        Assert.True(await bed.Applier.ApplyConvertedAsync(bed.Fact(Guid.CreateVersion7(), quotationId, orderId: orderId), Later, Ct));

        var snapshot = Assert.Single(bed.Quotations.Items);
        Assert.Equal((DealQuotationStatus.Converted, (Guid?)null), (snapshot.Status, snapshot.OrderId));
        Assert.Equal(bed.Pipeline.WonStage.Id, Assert.Single(bed.Deals.Items).StageId);
        Assert.Equal([orderId], bed.Gate.Entered);
    }

    [Fact]
    public async Task ADeletedOrderEntersTheGate()
    {
        var bed = new ApplierBed();
        var orderId = Guid.CreateVersion7();

        await bed.Applier.ApplyOrderDeletedAsync(new OrderDeletedFact(bed.TenantId, orderId, null), Later, Ct);

        Assert.Equal([orderId], bed.Gate.Entered);
    }
}
