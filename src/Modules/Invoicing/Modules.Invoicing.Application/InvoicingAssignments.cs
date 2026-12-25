using BuildingBlocks.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Un cambio de la asignación de una empresa: la fila que tiene hoy (<c>null</c> si no tiene) y a qué proveedor y conexión
/// pasa (<c>null</c> los dos para dejarla sin proveedor).</summary>
public sealed record AssignmentStep(
    Guid CompanyId,
    CompanyInvoicingProvider? Current,
    string? ProviderKey,
    Guid? ConnectionId);

/// <summary>
/// El núcleo de toda escritura de una asignación (<c>PUT /invoicing/companies/{id}/provider</c>). En orden: las facturas abiertas de lo que se suelta (409 con la lista,
/// <b>antes</b> de abrir la transacción, así que no cambia nada); la transacción; el candado exclusivo de la asignación de cada empresa
/// (<see cref="IInvoicingUnitOfWork.LockAssignmentsAsync"/>) y las facturas abiertas otra vez, ya con el candado (tarjeta 516: cierra la
/// carrera con una emisión que confirma su factura entre la primera comprobación y el commit); las filas (primero las que quedan sin proveedor y
/// después las que reciben uno, para que el índice único de la conexión nunca vea a dos empresas con la misma); el guardado (candado de
/// la empresa e índice únicos en <c>InvoicingUnitOfWork</c>); el proveedor refleja lo suyo <b>dentro</b> de la transacción; la auditoría;
/// el commit. Si algo falla, nada queda a medias: ni la fila ni lo que el proveedor escribió.
/// </summary>
public sealed class AssignmentWriter(
    IEnumerable<IInvoicingProvider> providers,
    ICompanyInvoicingProviderRepository repository,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    IInvoiceRepository invoices,
    IInvoicingOrders orders,
    IInvoicingProjectChargeLabels projectCharges)
{
    private static readonly string[] ChangedFields = ["provider", "connection"];

    /// <summary>Aplica los pasos y devuelve las filas resultantes, en el orden en que se pidieron.</summary>
    public async Task<IReadOnlyList<CompanyInvoicingProvider>> ApplyAsync(
        Guid tenantId, Guid actorId, IReadOnlyList<AssignmentStep> steps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(steps);
        // Primera comprobación, barata y sin candado: rechaza sin abrir la transacción.
        await EnsureNoOpenInvoicesAsync(tenantId, steps, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Tarjeta 516: el exclusivo de la asignación de cada empresa (LockAssignmentsAsync las ordena) va antes de cualquier guardado, que
        // toma el compartido de la empresa (orden fijo: asignación, luego referencia). Una emisión que ya leyó «factura con A» tiene el
        // compartido y confirma su factura antes de que este exclusivo se conceda; una que llega después espera y lee la conexión nueva.
        await unitOfWork.LockAssignmentsAsync(tenantId, [.. steps.Select(step => step.CompanyId)], cancellationToken);

        // Segunda comprobación, ya con el candado y en sentencia aparte: ve la factura que una emisión confirmó mientras se esperaba.
        await EnsureNoOpenInvoicesAsync(tenantId, steps, cancellationToken);
        var now = clock.UtcNow;
        var rows = new Dictionary<AssignmentStep, CompanyInvoicingProvider>();
        foreach (var phase in new[] { steps.Where(step => step.ConnectionId is null), steps.Where(step => step.ConnectionId is not null) })
        {
            var phaseSteps = phase.ToList();
            if (phaseSteps.Count == 0)
            {
                continue;
            }

            var changes = new List<InvoicingAssignmentChangeToApply>();
            foreach (var step in phaseSteps)
            {
                changes.Add(Write(tenantId, actorId, step, now, rows));
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            foreach (var change in changes)
            {
                await ReflectAsync(change, actorId, cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return [.. steps.Select(step => rows[step])];
    }

    private InvoicingAssignmentChangeToApply Write(
        Guid tenantId, Guid actorId, AssignmentStep step, DateTimeOffset now, Dictionary<AssignmentStep, CompanyInvoicingProvider> rows)
    {
        var row = step.Current;
        if (row is null)
        {
            row = CompanyInvoicingProvider.Create(tenantId, step.CompanyId, now);
            repository.Add(row);
        }

        var released = new Released(row.ProviderKey, row.ConnectionId);
        if (step.ConnectionId is { } connectionId)
        {
            row.Assign(step.ProviderKey!, connectionId, now);
        }
        else
        {
            row.Clear(now);
        }

        auditPublisher.Publish(
            tenantId,
            actorId,
            InvoicingAuditActions.AssignmentChanged,
            InvoicingAuditActions.CompanyResourceType,
            step.CompanyId.ToString(),
            "success",
            ChangedFields,
            now);
        rows[step] = row;
        return new InvoicingAssignmentChangeToApply(tenantId, step, released);
    }

    // Cada proveedor recibe sólo lo suyo: la conexión que soltó la empresa si era de él, y la que recibe si es de él. Si es el mismo
    // proveedor, una sola llamada con las dos.
    private async Task ReflectAsync(
        InvoicingAssignmentChangeToApply change,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var calls = new Dictionary<string, (Guid? Released, Guid? Assigned)>(StringComparer.Ordinal);
        if (change.Released is { ProviderKey: { } releasedKey, ConnectionId: { } releasedConnection })
        {
            calls[releasedKey] = (releasedConnection, null);
        }

        if (change.Step is { ProviderKey: { } assignedKey, ConnectionId: { } assignedConnection })
        {
            calls[assignedKey] = (calls.GetValueOrDefault(assignedKey).Released, assignedConnection);
        }

        foreach (var (key, (released, assigned)) in calls)
        {
            // Un proveedor que ya no está registrado no tiene nada que reflejar.
            if (InvoiceSupport.FindProvider(providers, key) is { } provider)
            {
                await provider.ApplyAssignmentAsync(
                    new InvoicingAssignmentChange(
                        change.TenantId,
                        change.Step.CompanyId,
                        released,
                        assigned,
                        actorId),
                    cancellationToken);
            }
        }
    }

    private async Task EnsureNoOpenInvoicesAsync(
        Guid tenantId, IReadOnlyList<AssignmentStep> steps, CancellationToken cancellationToken)
    {
        foreach (var step in steps)
        {
            await EnsureNoOpenInvoicesAsync(tenantId, step, cancellationToken);
        }
    }

    // Las facturas abiertas de la conexión que se suelta son de este módulo: se leen de su propio repositorio, sin preguntarle al proveedor.
    private async Task EnsureNoOpenInvoicesAsync(Guid tenantId, AssignmentStep step, CancellationToken cancellationToken)
    {
        if (step.Current is not { ConnectionId: { } released }
            || released == step.ConnectionId)
        {
            return;
        }

        var open = await invoices.ListOpenByConnectionAsync(tenantId, released, cancellationToken);
        if (open.Count == 0)
        {
            return;
        }

        // Una por origen (pedido o Cobro de proyecto): «por confirmar» si alguna fila suya es Unknown y «saliendo» si todas están Pending.
        // La de un cobro sale sin pedido, pero cuenta: soltar su conexión la dejaría sin dueño.
        var bySource = open.GroupBy(invoice => (invoice.OrderId, invoice.ProjectChargeId)).ToList();
        Guid[] orderIds = [.. bySource.Select(group => group.Key.OrderId).OfType<Guid>()];
        var labels = await orders.ListLabelsAsync(tenantId, orderIds, cancellationToken);
        Guid[] chargeIds = [.. bySource.Select(group => group.Key.ProjectChargeId).OfType<Guid>()];
        var projects = await projectCharges.ListAsync(tenantId, chargeIds, cancellationToken);
        throw new InvoicingOpenInvoicesException(
        [
            .. bySource.Select(group =>
            {
                var (orderId, chargeId) = group.Key;
                var order = orderId is { } id ? labels.GetValueOrDefault(id) : null;
                var project = chargeId is { } charge ? projects.GetValueOrDefault(charge) : null;
                return new InvoicingOpenInvoice(
                    orderId,
                    order?.OrderNumber,
                    group.Any(invoice => invoice.Status == InvoiceStatus.Unknown)
                        ? InvoicingOpenInvoiceStatus.ToConfirm
                        : InvoicingOpenInvoiceStatus.Sending,
                    project?.ProjectId,
                    chargeId,
                    project?.ProjectName);
            }),
        ]);
    }

    private sealed record Released(string? ProviderKey, Guid? ConnectionId);

    private sealed record InvoicingAssignmentChangeToApply(Guid TenantId, AssignmentStep Step, Released Released);
}
