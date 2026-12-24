using Modules.Pipeline.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pipeline.Application;

/// <summary>Spec 2026-10-13 §4.5: lo que traen <c>quotations.quotation.sent.v1</c> y <c>…converted.v1</c> (este último con el pedido), y
/// <c>quotations.project-quotation.approved.v1</c> (spec 2026-12-15 de aprobación: el mismo payload que sent, sin pedido).</summary>
public sealed record QuotationFact(
    Guid TenantId, Guid QuotationId, string QuotationNumber, Guid ClientId, Guid AdvisorMemberId, decimal Total, string Currency, Guid? OrderId);

/// <summary>Tarjeta 604: lo que trae <c>quotations.quotation.deleted.v1</c>. Sólo cuál quitar: ni número, ni cliente, ni total.</summary>
public sealed record QuotationDeletedFact(Guid TenantId, Guid QuotationId);

/// <summary>Spec 2026-10-15 §7: lo que trae <c>quotations.order.created.v1</c>. <c>Source</c> es el origen del pedido por nombre;
/// <c>QuotationId</c> es <c>null</c> en un pedido manual o de una integración.</summary>
public sealed record OrderFact(
    Guid TenantId, Guid OrderId, string OrderNumber, Guid ClientId, Guid AdvisorMemberId, decimal Total, string Currency, string Source, Guid? QuotationId);

/// <summary>§4.5: lo que trae <c>quotations.order.cancelled.v1</c>. Sin cotización (spec 2026-10-15) <c>QuotationId</c> es <c>null</c>.</summary>
public sealed record OrderCancelledFact(Guid TenantId, Guid OrderId, Guid? QuotationId, string Source);

/// <summary>Tarjeta 606: lo que Pipeline usa de <c>quotations.order.deleted.v1</c>. En un pedido manual <c>QuotationId</c> es
/// <c>null</c>.</summary>
public sealed record OrderDeletedFact(Guid TenantId, Guid OrderId, Guid? QuotationId);

/// <summary>
/// Spec 2026-10-13 §4.4, D17, D18 y D25–D28: lo que cada evento de Quotations le hace al negocio, con actor <c>System</c>. No
/// guarda: el worker guarda con la unidad de trabajo, en el mismo SaveChanges que el inbox. El resultado no depende del orden de
/// llegada (converted aplica primero las reglas de enlace de sent, D25) y un evento repetido no duplica nada. Una principal
/// anulada o vencida no dispara nada (D28): Quotations no emite evento por eso. Converted es terminal para sent: un sent que llega
/// después de la conversión no toca la foto, el monto ni el enlace.
///
/// Spec 2026-10-24 §4 «lo que llega tarde» (desvío F16): un evento que salió antes de una fusión trae el id del fusionado. Los
/// dos hechos que nombran cliente (<see cref="QuotationFact"/> y <see cref="OrderFact"/>) se resuelven al que quedó
/// <b>antes</b> de usarlos: si no, el sent le abriría un negocio a un cliente que ya no aparece en ninguna lista, y la
/// comparación del paso 2 tomaría el negocio ya movido por «de otro cliente» y desenlazaría su cotización.
/// </summary>
public sealed class QuotationEventApplier(
    ITenantModules tenantModules,
    IPipelineProvisioner provisioner,
    IDealRepository deals,
    IDealQuotationRepository quotations,
    IDealOrderRepository orders,
    IPipelineAuditRecorder audit,
    IPipelineCustomerDirectory customers,
    IOrderDeletionGate orderDeletions)
{
    /// <returns><c>false</c> si el tenant no tiene la capacidad (P12): el mensaje se marca procesado sin efecto.</returns>
    public Task<bool> ApplySentAsync(QuotationFact fact, DateTimeOffset now, CancellationToken cancellationToken) =>
        ApplyQuotationAsync(fact, QuotationEffect.Sent, now, cancellationToken);

    /// <returns>Ver <see cref="ApplySentAsync"/>.</returns>
    public Task<bool> ApplyConvertedAsync(QuotationFact fact, DateTimeOffset now, CancellationToken cancellationToken) =>
        ApplyQuotationAsync(fact, QuotationEffect.Converted, now, cancellationToken);

    /// <summary>
    /// Spec 2026-12-15 de aprobación (CA-3): el cliente aprobó una cotización de proyecto. Sigue el camino de <c>converted</c> (foto,
    /// enlace o negocio nuevo, principal y monto) y gana el negocio, pero la foto queda <see cref="DealQuotationStatus.Approved"/> y
    /// sin pedido. Sin <c>sent</c> previo (aprobada desde «lista») crea la foto y el negocio y lo gana; repetido refresca la foto y el monto pero no vuelve a ganar un negocio reabierto a mano.
    /// </summary>
    /// <returns>Ver <see cref="ApplySentAsync"/>.</returns>
    public Task<bool> ApplyApprovedAsync(QuotationFact fact, DateTimeOffset now, CancellationToken cancellationToken) =>
        ApplyQuotationAsync(fact, QuotationEffect.Approved, now, cancellationToken);

    /// <summary>
    /// Tarjeta 604 (spec 2026-12-22 §2.4): la cotización se eliminó. Quita su vínculo y nada más: si era la principal del negocio,
    /// <see cref="Deal.ClearPrimary"/> (D27: el monto queda manual con su último valor); y borra la foto, porque con
    /// <c>Unlink</c> quedaría suelta y <c>ListUnlinkedByCustomerAsync</c> la seguiría ofreciendo para enlazar. El negocio no se borra, no
    /// cambia de etapa ni se reabre. Sin foto no hace nada, lo que cubre también el mensaje repetido.
    /// <para>
    /// Red de seguridad (tarjeta 626): con las reglas de hoy casi siempre sale por «sin foto». Una cotización eliminable es un borrador
    /// sin <c>SentAt</c> ni plan, y la foto sólo nace con <c>sent</c>, <c>converted</c> o <c>approved</c>, que dejan uno de los dos. Se
    /// conserva porque el evento es contrato de la 604 y cubre una cotización que llegue a ser eliminable con foto ya creada.
    /// </para>
    /// </summary>
    /// <returns>Ver <see cref="ApplySentAsync"/>.</returns>
    public async Task<bool> ApplyDeletedAsync(QuotationDeletedFact fact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (!await IsEnabledAsync(fact.TenantId, cancellationToken))
        {
            return false;
        }

        var snapshot = await quotations.FindAsync(fact.TenantId, fact.QuotationId, cancellationToken);
        if (snapshot is null)
        {
            return true;
        }

        if (snapshot.DealId is { } dealId && await deals.FindAsync(fact.TenantId, dealId, cancellationToken) is { } deal)
        {
            if (deal.PrimaryQuotationId == fact.QuotationId)
            {
                deal.ClearPrimary(now);
            }

            Record(fact.TenantId, PipelineAuditActions.QuotationUnlinked, deal.Id, now);
        }

        quotations.Remove(snapshot);
        return true;
    }

    /// <summary>
    /// Spec 2026-10-15 §7: un pedido sin cotización gana el único negocio abierto del cliente o, si no hay ninguno, crea uno
    /// ganado (<see cref="DealSource.Order"/>). Con varios abiertos la foto queda suelta (D-O8). Un pedido con cotización no hace
    /// nada: el <c>converted</c> de esa cotización ya ganó el negocio. Idempotente por <c>(tenant, pedido)</c>. Un pedido que ya se
    /// eliminó (un reintento, o la carrera con su <c>deleted</c>) tampoco hace nada (tarjeta 719).
    /// </summary>
    public async Task<bool> ApplyOrderCreatedAsync(OrderFact fact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (fact.QuotationId is not null)
        {
            return true;
        }

        if (!await IsEnabledAsync(fact.TenantId, cancellationToken))
        {
            return false;
        }

        if (await orderDeletions.EnterAsync(fact.TenantId, fact.OrderId, cancellationToken))
        {
            return true;
        }

        fact = fact with { ClientId = await customers.ResolveSurvivorAsync(fact.TenantId, fact.ClientId, cancellationToken) };
        var pipeline = await provisioner.EnsureAsync(fact.TenantId, cancellationToken);
        if (await orders.FindAsync(fact.TenantId, fact.OrderId, cancellationToken) is not null)
        {
            return true;
        }

        var snapshot = DealOrder.Create(fact.TenantId, fact.OrderId, fact.OrderNumber, fact.ClientId, fact.Total, fact.Currency, fact.Source, now);
        orders.Add(snapshot);
        var open = await deals.ListOpenByCustomerAsync(fact.TenantId, fact.ClientId, cancellationToken);
        if (open.Count > 1)
        {
            return true;
        }

        Deal deal;
        if (open.Count == 1)
        {
            deal = open[0];
        }
        else if (!await CanReceiveDealsAsync(fact.TenantId, fact.ClientId, cancellationToken))
        {
            // Decisión del owner 2026-11-16: el pedido sigue; sólo queda suelto, como con varios negocios abiertos.
            return true;
        }
        else
        {
            deal = Deal.Create(fact.TenantId, pipeline, fact.ClientId, fact.AdvisorMemberId, fact.OrderNumber, fact.Total, fact.Currency, null,
                DealSource.Order, null, DealActor.ForSystem, now);
            deals.Add(deal);
            Record(fact.TenantId, PipelineAuditActions.DealCreated, deal.Id, now);
        }

        snapshot.LinkTo(deal.Id, now);
        Record(fact.TenantId, PipelineAuditActions.OrderLinked, deal.Id, now);

        // D18: con principal el monto sigue a la cotización; sin principal y sin monto, el del pedido es el mejor dato que hay.
        if (deal.PrimaryQuotationId is null && deal.Amount is null)
        {
            deal.Update(deal.Title, deal.OwnerMemberId, fact.Total, fact.Currency, deal.ExpectedCloseDate, now);
        }

        if (!deal.IsClosed)
        {
            deal.Win(pipeline, DealActor.ForSystem, now);
            Record(fact.TenantId, PipelineAuditActions.DealWon, deal.Id, now);
        }

        return true;
    }

    /// <summary>§4.4: si el negocio está ganado y su principal es la cotización de ese pedido, se reabre (D15). Sin cotización
    /// (spec 2026-10-15 §7), se reabre el negocio ganado al que quedó enlazada la foto del pedido.</summary>
    public async Task<bool> ApplyOrderCancelledAsync(OrderCancelledFact fact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (!await IsEnabledAsync(fact.TenantId, cancellationToken))
        {
            return false;
        }

        if (fact.QuotationId is not { } quotationId)
        {
            return await ApplyOrderWithoutQuotationCancelledAsync(fact, now, cancellationToken);
        }

        var snapshot = await quotations.FindAsync(fact.TenantId, quotationId, cancellationToken);
        if (snapshot is null)
        {
            return true;
        }

        // Un aviso de un pedido que ya no es el vigente de la cotización (llegó tarde) no marca la foto ni reabre nada.
        if (!snapshot.MarkOrderCancelled(fact.OrderId, now))
        {
            return true;
        }

        if (snapshot.DealId is not { } dealId || await deals.FindAsync(fact.TenantId, dealId, cancellationToken) is not { } deal)
        {
            return true;
        }

        var pipeline = await provisioner.EnsureAsync(fact.TenantId, cancellationToken);
        if (deal.PrimaryQuotationId != quotationId || deal.StageId != pipeline.WonStage.Id)
        {
            return true;
        }

        await ReopenAsync(fact.TenantId, pipeline, deal, now, cancellationToken);
        return true;
    }

    /// <summary>
    /// Tarjeta 606: el pedido se eliminó. Sin cotización se borra su foto (suelta seguiría ofreciéndose para enlazar); con
    /// cotización, su foto deja de apuntar a él si era el pedido vigente. El negocio no se borra, no cambia de etapa ni de monto y no
    /// se reabre. Sin foto, o con otro pedido vigente, no hace nada, lo que cubre también el mensaje repetido.
    /// <para>
    /// Entra al candado del pedido (tarjeta 719): si un <c>created</c> o un <c>converted</c> va primero, espera su commit y ve la foto;
    /// si va primero este evento, el otro ve el borrado al entrar.
    /// </para>
    /// </summary>
    /// <returns>Ver <see cref="ApplySentAsync"/>.</returns>
    public async Task<bool> ApplyOrderDeletedAsync(OrderDeletedFact fact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (!await IsEnabledAsync(fact.TenantId, cancellationToken))
        {
            return false;
        }

        await orderDeletions.EnterAsync(fact.TenantId, fact.OrderId, cancellationToken);

        Guid? dealId;
        if (fact.QuotationId is { } quotationId)
        {
            var quotation = await quotations.FindAsync(fact.TenantId, quotationId, cancellationToken);
            if (quotation is null || !quotation.ClearOrder(fact.OrderId, now))
            {
                return true;
            }

            dealId = quotation.DealId;
        }
        else
        {
            var order = await orders.FindAsync(fact.TenantId, fact.OrderId, cancellationToken);
            if (order is null)
            {
                return true;
            }

            orders.Remove(order);
            dealId = order.DealId;
        }

        if (dealId is { } linked)
        {
            Record(fact.TenantId, PipelineAuditActions.OrderUnlinked, linked, now);
        }

        return true;
    }

    private async Task<bool> CanReceiveDealsAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        DealCustomers.CanReceiveDeals((await customers.FindAsync(tenantId, [customerId], cancellationToken)).GetValueOrDefault(customerId));

    private async Task<bool> ApplyOrderWithoutQuotationCancelledAsync(OrderCancelledFact fact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshot = await orders.FindAsync(fact.TenantId, fact.OrderId, cancellationToken);
        if (snapshot is null || !snapshot.MarkCancelled(now))
        {
            return true;
        }

        if (snapshot.DealId is not { } dealId || await deals.FindAsync(fact.TenantId, dealId, cancellationToken) is not { } deal)
        {
            return true;
        }

        var pipeline = await provisioner.EnsureAsync(fact.TenantId, cancellationToken);
        if (deal.StageId == pipeline.WonStage.Id)
        {
            await ReopenAsync(fact.TenantId, pipeline, deal, now, cancellationToken);
        }

        return true;
    }

    private async Task ReopenAsync(Guid tenantId, SalesPipeline pipeline, Deal deal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lastOpen = await deals.FindLastOpenStageIdAsync(tenantId, deal.Id, cancellationToken);
        deal.Reopen(pipeline, lastOpen, DealActor.ForSystem, now);
        Record(tenantId, PipelineAuditActions.DealReopened, deal.Id, now);
    }

    // Qué hecho de la cotización se está aplicando: sent avanza, converted y approved ganan (converted con pedido, approved sin él).
    private enum QuotationEffect
    {
        Sent,
        Converted,
        Approved,
    }

    private async Task<bool> ApplyQuotationAsync(QuotationFact fact, QuotationEffect effect, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (!await IsEnabledAsync(fact.TenantId, cancellationToken))
        {
            return false;
        }

        // Un converted de un pedido ya eliminado gana igual, pero sin pedido (spec 606 DP-3, tarjeta 719).
        if (effect == QuotationEffect.Converted
            && fact.OrderId is { } orderId
            && await orderDeletions.EnterAsync(fact.TenantId, orderId, cancellationToken))
        {
            fact = fact with { OrderId = null };
        }

        // Antes de la foto y del paso 2: con el id del fusionado, el negocio ya movido parecería de otro cliente.
        fact = fact with { ClientId = await customers.ResolveSurvivorAsync(fact.TenantId, fact.ClientId, cancellationToken) };
        var pipeline = await provisioner.EnsureAsync(fact.TenantId, cancellationToken);

        // Paso 1: la foto.
        var snapshot = await quotations.FindAsync(fact.TenantId, fact.QuotationId, cancellationToken);

        // Converted y Approved son terminales para sent: un sent tardío (reintento) trae un total o un cliente viejos y no puede pisar el
        // monto del negocio ganado ni desenlazar su principal. Un approved que llega a una foto ya convertida tampoco la toca.
        if (effect != QuotationEffect.Converted
            && (snapshot?.Status == DealQuotationStatus.Converted
                || (effect == QuotationEffect.Sent && snapshot?.Status == DealQuotationStatus.Approved)))
        {
            return true;
        }

        if (snapshot is null)
        {
            snapshot = DealQuotation.Create(fact.TenantId, fact.QuotationId, fact.QuotationNumber, fact.ClientId, fact.Total, fact.Currency, now);
            quotations.Add(snapshot);
        }

        // Con converted gana si su pedido no llegó anulado; con approved, sólo en la primera aprobación (un approved repetido es el mismo
        // hecho reentregado y no pisa un negocio que alguien reabrió a mano). Sent no gana.
        // Para converted la condición se evalúa DESPUÉS de Refresh (un converted con pedido nuevo borra la anulación anterior).
        bool? firstApproval = null;
        if (effect == QuotationEffect.Approved)
        {
            firstApproval = snapshot.MarkApproved(fact.QuotationNumber, fact.ClientId, fact.Total, fact.Currency, now);
        }
        else
        {
            snapshot.Refresh(fact.QuotationNumber, fact.ClientId, fact.Total, fact.Currency, effect == QuotationEffect.Converted, fact.OrderId, now);
        }

        // Paso 2 (D27): enlazada a un negocio de otro cliente → se desenlaza y se sigue como si nunca lo hubiera estado.
        var deal = snapshot.DealId is { } linkedId ? await deals.FindAsync(fact.TenantId, linkedId, cancellationToken) : null;
        if (deal is not null && deal.CustomerId != fact.ClientId)
        {
            if (deal.PrimaryQuotationId == fact.QuotationId)
            {
                deal.ClearPrimary(now);
            }

            snapshot.Unlink(now);
            Record(fact.TenantId, PipelineAuditActions.QuotationUnlinked, deal.Id, now);
            deal = null;
        }

        // Paso 3: enlace. Con varios negocios abiertos del cliente queda suelta: el asesor elige desde el negocio.
        if (deal is null)
        {
            var open = await deals.ListOpenByCustomerAsync(fact.TenantId, fact.ClientId, cancellationToken);
            if (open.Count > 1)
            {
                return true;
            }

            if (open.Count == 1)
            {
                deal = open[0];
            }
            else if (!await CanReceiveDealsAsync(fact.TenantId, fact.ClientId, cancellationToken))
            {
                // Decisión del owner 2026-11-16: la cotización sigue; sólo queda suelta, como con varios negocios abiertos.
                return true;
            }
            else
            {
                deal = Deal.Create(fact.TenantId, pipeline, fact.ClientId, fact.AdvisorMemberId, fact.QuotationNumber, fact.Total,
                    fact.Currency, null, DealSource.Quotation, null, DealActor.ForSystem, now);
                deals.Add(deal);
                Record(fact.TenantId, PipelineAuditActions.DealCreated, deal.Id, now);
            }

            snapshot.LinkTo(deal.Id, now);
            Record(fact.TenantId, PipelineAuditActions.QuotationLinked, deal.Id, now);
        }

        // Paso 4 (D17, D18, D26): la principal y el monto. El monto sólo se refresca acá.
        if (deal.PrimaryQuotationId is null)
        {
            deal.SetPrimaryQuotation(fact.QuotationId, fact.Total, fact.Currency, now);
            Record(fact.TenantId, PipelineAuditActions.PrimaryQuotationSet, deal.Id, now);
        }
        else if (deal.PrimaryQuotationId == fact.QuotationId)
        {
            deal.FollowPrimary(fact.Total, fact.Currency, now);
        }

        // Paso 5: sent avanza sólo hacia adelante (D17); converted de la principal de un abierto gana (D25), salvo que su pedido
        // ya llegó anulado (un converted repetido o desordenado no vuelve a ganar el negocio que el order.cancelled reabrió); approved
        // gana sólo si la foto entró a Approved ahora (sin pedido que anular, pero un approved repetido no vuelve a ganar).
        if (effect == QuotationEffect.Sent)
        {
            if (deal.AdvanceToQuotationStage(pipeline, DealActor.ForSystem, now))
            {
                Record(fact.TenantId, PipelineAuditActions.DealMoved, deal.Id, now);
            }
        }
        else if (deal.PrimaryQuotationId == fact.QuotationId && !deal.IsClosed && (firstApproval ?? snapshot.OrderCancelledAt is null))
        {
            deal.Win(pipeline, DealActor.ForSystem, now);
            Record(fact.TenantId, PipelineAuditActions.DealWon, deal.Id, now);
        }

        return true;
    }

    private async Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await tenantModules.FindAsync(tenantId, cancellationToken) is { } modules && modules.IsEnabled(TenantModuleKeys.Pipeline);

    // §6.3: lo del worker no tiene una persona detrás: System y actor vacío (H15).
    private void Record(Guid tenantId, string action, Guid dealId, DateTimeOffset now) =>
        audit.Record(tenantId, Guid.Empty, true, action, PipelineAuditActions.DealResource, dealId, now);
}
