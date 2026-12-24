using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que se puede hacer con un cobro. Viaja por nombre: el frontend tiene el diccionario. <see cref="Invoice"/> y
/// <see cref="MarkPaid"/> marcan; <see cref="EditInvoice"/> y <see cref="EditPayment"/> corrigen, para que corregir no se confunda con marcar.
/// <see cref="EditLines"/>, <see cref="Confirm"/> y <see cref="Delete"/> son las del borrador por horas (tarjeta 651). <c>Confirm</c> se ofrece
/// también sin líneas incluidas: el agregado no conoce sus líneas y la pantalla sí.</summary>
public enum ProjectChargeAction
{
    Void,
    Charge,
    Invoice,
    EditInvoice,
    RemoveInvoice,
    MarkPaid,
    EditPayment,
    RemovePayment,
    EditLines,
    Confirm,
    Delete,
    GeneratePreInvoice,
    SendPreInvoice,
    RespondPreInvoice,
    VoidPreInvoice,
    SetPurchaseOrder,
}

/// <summary>Los cobros de un proyecto, del más nuevo al más viejo, en su forma de dominio y como la pantalla los dibuja. Quien lee el plan usa
/// los primeros para decidir a qué cobro apunta cada hito y cuánto suman; los segundos viajan tal cual.</summary>
public sealed class ProjectChargeSet(IReadOnlyList<ProjectCharge> charges, IReadOnlyList<ProjectChargeDto> dtos)
{
    public IReadOnlyList<ProjectCharge> Charges { get; } = charges;

    public IReadOnlyList<ProjectChargeDto> Dtos { get; } = dtos;

    /// <summary>El más reciente (el de número mayor) de ese hito, también si está anulado; <c>null</c> si nadie lo ha tocado.</summary>
    public ProjectCharge? LatestOfMilestone(Guid milestoneId) =>
        Charges.Where(charge => charge.MilestoneId == milestoneId).MaxBy(charge => charge.Number);

    /// <summary>El más reciente del soporte, con la misma regla que <see cref="LatestOfMilestone"/>.</summary>
    public ProjectCharge? LatestOfSupport() =>
        Charges.Where(charge => charge.Kind == ProjectChargeKind.Support).MaxBy(charge => charge.Number);
}

/// <summary>
/// El cobro tal como la pestaña Cobros lo dibuja, compartido por marcar, anular y leer el plan (calco de <see cref="TimeEntryListComposer"/>):
/// una consulta de los cobros del proyecto y <b>una</b> llamada a <c>FindNamesAsync</c> con quienes marcaron, sin una consulta por fila. Un
/// borrador no guarda montos (tarjeta 650): los calcula <see cref="ProjectChargeDraftReader"/>, y hay a lo sumo uno. Lo que el
/// proyecto exige para facturar (<see cref="ProjectInvoiceGate"/>, tarjetas 658 y 664) se lee una vez por lista.
/// </summary>
public sealed class ProjectChargeComposer(
    IProjectChargeRepository charges,
    IProjectsMemberDirectory members,
    ProjectChargeDraftReader draftReader,
    ProjectInvoiceGateReader gates)
{
    /// <summary>Todos los cobros del proyecto, también los anulados, del más nuevo al más viejo.</summary>
    public async Task<ProjectChargeSet> LoadAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var all = await charges.ListByProjectAsync(tenantId, project.Id, cancellationToken);
        return await ComposeSetAsync(tenantId, project, all, computed: null, cancellationToken);
    }

    /// <summary>Lo mismo con los cobros ya leídos: los montos de un borrador se calculan con esa misma foto (tarjeta 655).
    /// <paramref name="computed"/> son los de un borrador que quien llama ya calculó, para no calcularlo dos veces.</summary>
    public async Task<ProjectChargeSet> ComposeSetAsync(
        Guid tenantId,
        Project project,
        IReadOnlyList<ProjectCharge> all,
        (Guid ChargeId, ProjectChargeAmounts Amounts)? computed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(all);
        var drafts = new Dictionary<Guid, ProjectChargeAmounts>();
        foreach (var draft in all.Where(charge => charge.IsOpenDraft))
        {
            drafts[draft.Id] = computed is { } known && known.ChargeId == draft.Id
                ? known.Amounts
                : (await draftReader.ReadAsync(tenantId, project, draft, all, cancellationToken)).Draft.Amounts;
        }

        var names = await members.FindNamesAsync(
            tenantId, all.Where(charge => charge.CreatedByMemberId is not null).Select(charge => charge.CreatedByMemberId!.Value).Distinct().ToList(),
            cancellationToken);
        var confirmed = all.Where(charge => charge.Status == ProjectChargeStatus.Confirmed).Select(charge => charge.Id).ToList();
        var (gate, orders) = await gates.ReadWithOrdersAsync(tenantId, project.Id, confirmed, cancellationToken);
        var ordersById = orders.ToDictionary(order => order.Id);
        var lookup = new ProjectChargeSet(all, []);
        return new ProjectChargeSet(
            all,
            [.. all.Select(charge => ToDto(
                charge, drafts.GetValueOrDefault(charge.Id) ?? AmountsOf(charge), names, ActionsOf(charge, lookup, gate),
                PurchaseOrderOf(charge, ordersById)))]);
    }

    /// <summary>El cobro <paramref name="chargeId"/> ya guardado, con su nombre y sus acciones permitidas.</summary>
    public async Task<ProjectChargeDto> ComposeOneAsync(
        Guid tenantId, Project project, Guid chargeId, CancellationToken cancellationToken) =>
        (await LoadAsync(tenantId, project, cancellationToken)).Dtos.Single(dto => dto.Id == chargeId);

    private static ProjectChargeAmounts AmountsOf(ProjectCharge charge) =>
        new(charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount);

    private static ProjectChargePurchaseOrderDto? PurchaseOrderOf(
        ProjectCharge charge, Dictionary<Guid, ClientPurchaseOrder> orders) =>
        charge.PurchaseOrderId is { } id && orders.TryGetValue(id, out var order)
            ? new ProjectChargePurchaseOrderDto(order.Id, order.Number, !order.IsInForce)
            : null;

    private static ProjectChargeDto ToDto(
        ProjectCharge charge,
        ProjectChargeAmounts amounts,
        IReadOnlyDictionary<Guid, string> names,
        IReadOnlyList<string> actions,
        ProjectChargePurchaseOrderDto? purchaseOrder) =>
        new(
            charge.Id,
            charge.Number,
            charge.Kind.ToString(),
            charge.Status.ToString(),
            charge.Concept,
            charge.Currency,
            amounts.Base,
            amounts.TaxableBase,
            amounts.ExemptBase,
            amounts.TaxAmount,
            amounts.Total,
            charge.MilestoneId,
            charge.PeriodFrom,
            charge.PeriodTo,
            charge.InvoiceNumber is { } number && charge.InvoiceIssuedOn is { } issuedOn ? new ProjectChargeInvoiceDto(number, issuedOn) : null,
            charge.PaidOn is { } paidOn ? new ProjectChargePaymentDto(paidOn, charge.PaymentNote) : null,
            PreInvoiceOf(charge),
            purchaseOrder,
            charge.ClientNote,
            charge.VoidReason,
            charge.VoidedAt,
            charge.CreatedAt,
            charge.CreatedByMemberId is { } member ? names.GetValueOrDefault(member) ?? ProjectBoardComposer.NoName : null,
            actions,
            charge.Version);

    // La más reciente, también si ya es final; nunca la cuenta de los ajustes: la que se congeló o la que se completó.
    private static ProjectPreInvoiceDto? PreInvoiceOf(ProjectCharge charge) =>
        charge.LatestPreInvoice is { } preInvoice
            ? new ProjectPreInvoiceDto(
                preInvoice.Number,
                preInvoice.Status.ToString(),
                preInvoice.SentAt,
                preInvoice.RespondedAt,
                preInvoice.RespondedBy?.ToString(),
                preInvoice.Comment,
                ProjectBillingAccountDto.Of(preInvoice.BillingAccount))
            : null;

    /// <summary>Nombra lo que el cobro permite (<c>CanVoid</c>, <c>CanInvoice</c>… de <see cref="ProjectCharge"/>), en el orden de la pantalla:
    /// el estado y el origen de la factura los decide el agregado, no esta clase (tarjeta 687). Uno anulado se vuelve a marcar (<c>Charge</c>, por
    /// la ruta de su hito o del soporte) sólo si además es el más reciente de lo suyo: eso necesita los demás cobros, que el agregado no conoce.
    /// Uno que ya se reemplazó no ofrece nada, ni los cobros que ninguna ruta vuelve a marcar. Quitar el pago de un anticipo que otro cobro
    /// vigente descontó tampoco se ofrece (tarjeta 655), por lo mismo: hacen falta los demás cobros.</summary>
    private static List<string> ActionsOf(ProjectCharge charge, ProjectChargeSet all, ProjectInvoiceGate gate)
    {
        List<string> actions = [];
        if (charge.CanEditLines)
        {
            actions.Add(nameof(ProjectChargeAction.EditLines));
        }

        if (charge.CanConfirm)
        {
            actions.Add(nameof(ProjectChargeAction.Confirm));
        }

        if (charge.CanDelete)
        {
            actions.Add(nameof(ProjectChargeAction.Delete));
        }

        if (charge.CanVoid(gate))
        {
            actions.Add(nameof(ProjectChargeAction.Void));
        }

        if (charge.CanGeneratePreInvoice(gate.PreInvoiceRequired))
        {
            actions.Add(nameof(ProjectChargeAction.GeneratePreInvoice));
        }

        if (charge.CanSendPreInvoice)
        {
            actions.Add(nameof(ProjectChargeAction.SendPreInvoice));
        }

        if (charge.CanRespondPreInvoice)
        {
            actions.Add(nameof(ProjectChargeAction.RespondPreInvoice));
        }

        if (charge.CanVoidPreInvoice(new ProjectInvoiceGate(false, false, new HashSet<Guid>(), new HashSet<Guid>())))
        {
            actions.Add(nameof(ProjectChargeAction.VoidPreInvoice));
        }

        if (charge.CanInvoice(gate))
        {
            actions.Add(nameof(ProjectChargeAction.Invoice));
        }

        if (charge.CanEditInvoice)
        {
            actions.Add(nameof(ProjectChargeAction.EditInvoice));
        }

        if (charge.CanRemoveInvoice)
        {
            actions.Add(nameof(ProjectChargeAction.RemoveInvoice));
        }

        if (charge.CanMarkPaid)
        {
            actions.Add(nameof(ProjectChargeAction.MarkPaid));
        }

        if (charge.CanEditPayment)
        {
            actions.Add(nameof(ProjectChargeAction.EditPayment));
        }

        // Un anticipo ya descontado conserva su pago: es el mismo criterio con que el agregado responde 422 (tarjeta 655).
        if (charge.CanRemovePayment && !ProjectAdvance.IsInUse(charge.Id, all.Charges))
        {
            actions.Add(nameof(ProjectChargeAction.RemovePayment));
        }

        if (charge.CanChargeAgain && IsLatestOfItsOwn(charge, all))
        {
            actions.Add(nameof(ProjectChargeAction.Charge));
        }

        // La orden de compra del cliente, de última: sólo si hay algo que hacer (una vigente en el proyecto o una que ya lleva).
        var currentInForce = charge.PurchaseOrderId is { } order && gate.PurchaseOrdersInForce.Contains(order);
        if (charge.CanSetPurchaseOrder(currentInForce)
            && (gate.PurchaseOrdersInForce.Count > 0 || charge.PurchaseOrderId is not null))
        {
            actions.Add(nameof(ProjectChargeAction.SetPurchaseOrder));
        }

        return actions;
    }

    private static bool IsLatestOfItsOwn(ProjectCharge charge, ProjectChargeSet all)
    {
        var latest = charge.Kind switch
        {
            ProjectChargeKind.Milestone when charge.MilestoneId is { } milestoneId => all.LatestOfMilestone(milestoneId),
            ProjectChargeKind.Support => all.LatestOfSupport(),
            _ => null,
        };
        return latest?.Id == charge.Id;
    }
}
