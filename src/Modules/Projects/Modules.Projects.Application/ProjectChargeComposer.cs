using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que se puede hacer con un cobro. Viaja por nombre: el frontend tiene el diccionario. <see cref="Invoice"/> y
/// <see cref="MarkPaid"/> marcan; <see cref="EditInvoice"/> y <see cref="EditPayment"/> corrigen, para que corregir no se confunda con marcar.</summary>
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
/// una consulta de los cobros del proyecto y <b>una</b> llamada a <c>FindNamesAsync</c> con quienes marcaron, sin una consulta por fila.
/// </summary>
public sealed class ProjectChargeComposer(IProjectChargeRepository charges, IProjectsMemberDirectory members)
{
    /// <summary>Todos los cobros del proyecto, también los anulados, del más nuevo al más viejo.</summary>
    public async Task<ProjectChargeSet> LoadAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var all = await charges.ListByProjectAsync(tenantId, projectId, cancellationToken);
        var names = await members.FindNamesAsync(
            tenantId, all.Where(charge => charge.CreatedByMemberId is not null).Select(charge => charge.CreatedByMemberId!.Value).Distinct().ToList(),
            cancellationToken);
        var lookup = new ProjectChargeSet(all, []);
        return new ProjectChargeSet(all, [.. all.Select(charge => ToDto(charge, names, ActionsOf(charge, lookup)))]);
    }

    /// <summary>El cobro <paramref name="chargeId"/> ya guardado, con su nombre y sus acciones permitidas.</summary>
    public async Task<ProjectChargeDto> ComposeOneAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        (await LoadAsync(tenantId, projectId, cancellationToken)).Dtos.Single(dto => dto.Id == chargeId);

    private static ProjectChargeDto ToDto(ProjectCharge charge, IReadOnlyDictionary<Guid, string> names, IReadOnlyList<string> actions) =>
        new(
            charge.Id,
            charge.Number,
            charge.Kind.ToString(),
            charge.Status.ToString(),
            charge.Concept,
            charge.Base,
            charge.TaxableBase,
            charge.ExemptBase,
            charge.TaxAmount,
            charge.Total,
            charge.MilestoneId,
            charge.PeriodFrom,
            charge.PeriodTo,
            charge.InvoiceNumber is { } number && charge.InvoiceIssuedOn is { } issuedOn ? new ProjectChargeInvoiceDto(number, issuedOn) : null,
            charge.PaidOn is { } paidOn ? new ProjectChargePaymentDto(paidOn, charge.PaymentNote) : null,
            charge.VoidReason,
            charge.VoidedAt,
            charge.CreatedAt,
            charge.CreatedByMemberId is { } member ? names.GetValueOrDefault(member) ?? ProjectBoardComposer.NoName : null,
            actions,
            charge.Version);

    /// <summary>Nombra lo que el cobro permite (<c>CanVoid</c>, <c>CanInvoice</c>… de <see cref="ProjectCharge"/>), en el orden de la pantalla:
    /// el estado y el origen de la factura los decide el agregado, no esta clase (tarjeta 687). Uno anulado se vuelve a marcar (<c>Charge</c>, por
    /// la ruta de su hito o del soporte) sólo si además es el más reciente de lo suyo: eso necesita los demás cobros, que el agregado no conoce.
    /// Uno que ya se reemplazó no ofrece nada, ni los cobros que ninguna ruta vuelve a marcar.</summary>
    private static List<string> ActionsOf(ProjectCharge charge, ProjectChargeSet all)
    {
        List<string> actions = [];
        if (charge.CanVoid)
        {
            actions.Add(nameof(ProjectChargeAction.Void));
        }

        if (charge.CanInvoice)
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

        if (charge.CanRemovePayment)
        {
            actions.Add(nameof(ProjectChargeAction.RemovePayment));
        }

        if (charge.CanChargeAgain && IsLatestOfItsOwn(charge, all))
        {
            actions.Add(nameof(ProjectChargeAction.Charge));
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
