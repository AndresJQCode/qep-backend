using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// Escribe las órdenes de compra del cliente (tarjeta 664). Toda escritura sigue el mismo orden: transacción, <b>candado del consecutivo de
/// cobros</b> (<see cref="IProjectChargeNumberGenerator.LockAsync"/>, que no gasta número), lectura de <b>todas</b> las órdenes y cobros del
/// proyecto con seguimiento, decisión, guardado con su auditoría y commit. Con ese candado marcar un hito y cubrirlo van en fila. Aquí vive, en un
/// solo sitio, quién cubre un hito y quién cubre un cobro.
/// </summary>
public sealed class ClientPurchaseOrderWriter(
    IClock clock,
    IExecutionContext executionContext,
    IProjectsUnitOfWork unitOfWork,
    IClientPurchaseOrderRepository orders,
    IProjectChargeRepository charges,
    IProjectChargeNumberGenerator numbers,
    IProjectsAuditPublisher auditPublisher)
{
    // Los nombres de los campos, nunca sus valores.
    private static readonly string[] CreatedFields = ["number", "issuedOn", "amount", "note", "fileId", "milestoneIds"];

    private static readonly string[] ChargeFields = ["purchaseOrderId"];

    /// <summary>
    /// Crea la orden y le pone a los cobros que cubre: los de <paramref name="chargeIds"/> y los cobros vivos de sus hitos; y cubrir el cobro de un
    /// hito cubre también el hito. Orden de errores, todo bajo el candado: cobro 404, anulado 422 <c>already_voided</c>, ya cubierto 422
    /// <c>already_covered</c> y número repetido 422 <c>validation.failed</c>. Devuelve la orden y los cobros del proyecto como quedaron.
    /// </summary>
    public async Task<(ClientPurchaseOrder Order, IReadOnlyList<ProjectCharge> Charges)> CreateAsync(
        Guid tenantId,
        Guid projectId,
        ClientPurchaseOrderData data,
        IReadOnlyCollection<Guid> chargeIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(chargeIds);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var (existing, all) = await LockAndReadAsync(tenantId, projectId, cancellationToken);
        var given = chargeIds.Distinct()
            .Select(id => all.FirstOrDefault(charge => charge.Id == id) ?? throw ProjectsNotFound.Charge(id))
            .ToList();
        if (given.Any(charge => charge.Status == ProjectChargeStatus.Voided))
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ChargeAlreadyVoided, "A voided charge takes no purchase order.");
        }

        EnsureNotCovered(existing, all, data.MilestoneIds, given);
        if (existing.Any(order => order.IsInForce && string.Equals(order.Number, data.Number.Trim(), StringComparison.Ordinal)))
        {
            throw ProjectWriteRules.ClientPurchaseOrderNumberTaken();
        }

        var milestones = data.MilestoneIds
            .Concat(given.Where(charge => charge.MilestoneId is not null).Select(charge => charge.MilestoneId!.Value))
            .Distinct()
            .ToList();
        var covered = given.Concat(milestones.Select(milestone => LiveOfMilestone(all, milestone)).OfType<ProjectCharge>()).Distinct();

        var now = clock.UtcNow;
        var created = ClientPurchaseOrder.Create(tenantId, projectId, data with { MilestoneIds = milestones }, now);
        foreach (var charge in covered)
        {
            // Sin ninguna vigente (lo acaba de comprobar EnsureNotCovered): también vale en uno facturado o pagado.
            SetOrder(tenantId, charge, created.Id, currentInForce: false, now);
        }

        orders.Add(created);
        Publish(tenantId, ProjectsAuditActions.ClientPurchaseOrderCreated, ProjectsAuditActions.Resources.ClientPurchaseOrder, created.Id, CreatedFields, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (created, all);
    }

    // El candado va antes de leer: leer primero dejaría pasar dos órdenes del mismo cobro a la vez.
    private async Task<(IReadOnlyList<ClientPurchaseOrder> Orders, IReadOnlyList<ProjectCharge> Charges)> LockAndReadAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await numbers.LockAsync(tenantId, cancellationToken);
        return (
            await orders.ListByProjectForUpdateAsync(tenantId, projectId, cancellationToken),
            await charges.ListByProjectForUpdateAsync(tenantId, projectId, cancellationToken));
    }

    private static void EnsureNotCovered(
        IReadOnlyList<ClientPurchaseOrder> existing,
        IReadOnlyList<ProjectCharge> all,
        IReadOnlyCollection<Guid> milestoneIds,
        IReadOnlyList<ProjectCharge> given)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (milestoneIds.Any(milestone =>
                CoveringMilestone(existing, milestone) is not null
                || IsInForce(existing, LiveOfMilestone(all, milestone)?.PurchaseOrderId)))
        {
            errors["MilestoneIds"] = ["Uno de los hitos ya tiene una orden vigente."];
        }

        if (given.Any(charge =>
                IsInForce(existing, charge.PurchaseOrderId)
                || (charge.MilestoneId is { } milestone && CoveringMilestone(existing, milestone) is not null)))
        {
            errors["ChargeIds"] = ["Uno de los cobros ya tiene una orden vigente."];
        }

        if (errors.Count > 0)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.PurchaseOrderAlreadyCovered, "A milestone or a charge already has a purchase order in force.", errors);
        }
    }

    private static ClientPurchaseOrder? CoveringMilestone(IReadOnlyList<ClientPurchaseOrder> existing, Guid milestoneId) =>
        existing.FirstOrDefault(order => order.CoversMilestone(milestoneId));

    private static bool IsInForce(IReadOnlyList<ClientPurchaseOrder> existing, Guid? orderId) =>
        orderId is { } id && existing.Any(order => order.Id == id && order.IsInForce);

    private static ProjectCharge? LiveOfMilestone(IReadOnlyList<ProjectCharge> all, Guid milestoneId) =>
        all.FirstOrDefault(charge => charge.MilestoneId == milestoneId && charge.Status != ProjectChargeStatus.Voided);

    // Cambia la orden de un cobro y audita el cobro; la misma orden no hace nada.
    private bool SetOrder(Guid tenantId, ProjectCharge charge, Guid? orderId, bool currentInForce, DateTimeOffset now)
    {
        if (!charge.SetPurchaseOrder(orderId, currentInForce, now))
        {
            return false;
        }

        Publish(tenantId, ProjectsAuditActions.ChargePurchaseOrderSet, ProjectsAuditActions.Resources.Charge, charge.Id, ChargeFields, now);
        return true;
    }

    private void Publish(Guid tenantId, string action, string resource, Guid resourceId, string[] fields, DateTimeOffset now) =>
        auditPublisher.Publish(
            tenantId, executionContext.SubjectId, action, resource, resourceId.ToString(), "success", fields, now);
}
