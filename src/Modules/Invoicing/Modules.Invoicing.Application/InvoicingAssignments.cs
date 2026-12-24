using BuildingBlocks.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Un cambio de la asignación de una empresa: la fila que tiene hoy (<c>null</c> si no tiene) y a qué proveedor y conexión
/// pasa (<c>null</c> los dos para dejarla sin proveedor). <paramref name="CheckOpenInvoices"/> dice si soltar la conexión vigente exige que
/// no tenga facturas abiertas: se apaga sólo para una conexión que ya no existe, cuyas facturas ninguna pantalla puede resolver.
/// <paramref name="ExpectedConnectionVersion"/> es la versión que quien llama vio de la configuración del proveedor para la conexión que
/// se asigna (o, en un paso que sólo suelta, la que suelta): opaca, sólo se reenvía a ese proveedor
/// (<see cref="InvoicingAssignmentChange.ExpectedConnectionVersion"/>).</summary>
public sealed record AssignmentStep(
    Guid CompanyId,
    CompanyInvoicingProvider? Current,
    string? ProviderKey,
    Guid? ConnectionId,
    bool CheckOpenInvoices = true,
    long? ExpectedConnectionVersion = null);

/// <summary>
/// El núcleo de toda escritura de una asignación, el mismo para <c>PUT /invoicing/companies/{id}/provider</c> y para la ruta vieja
/// de configuración del proveedor (CA-5: una sola regla para los dos caminos). En orden: las facturas abiertas de lo que se suelta (409 con la lista,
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
                        actorId,
                        // La versión es de la conexión que quien llama nombró: la que este paso asigna o, si el paso sólo suelta, la que
                        // suelta. Un paso que asigna no se la da a la llamada de otro proveedor que sólo suelta una conexión vieja.
                        assigned is not null || change.Step.ConnectionId is null ? change.Step.ExpectedConnectionVersion : null),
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
        if (!step.CheckOpenInvoices
            || step.Current is not { ConnectionId: { } released }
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

/// <summary>Cómo terminó mover una conexión a una empresa por la ruta vieja.</summary>
public enum InvoicingMoveOutcome
{
    Assigned,

    /// <summary>La empresa ya factura con otra conexión que existe: la ruta vieja del proveedor responde su 409 de «empresa ocupada».</summary>
    CompanyTaken,
}

/// <summary>
/// El servicio de aplicación que usa quien todavía habla en términos de «la conexión A factura para la empresa Y»: la ruta vieja del proveedor
/// y la emisión de sus facturas (spec 2026-12-15 §2). Escribe por el mismo <see cref="AssignmentWriter"/> que el <c>PUT</c> nuevo.
/// </summary>
public sealed class InvoicingAssignments(
    IEnumerable<IInvoicingProvider> providers,
    ICompanyInvoicingProviderRepository repository,
    AssignmentWriter writer)
{
    /// <summary>La conexión con la que factura la empresa, si es una de ese proveedor; <c>null</c> si no factura o factura con otro.</summary>
    public async Task<Guid?> FindConnectionAsync(
        Guid tenantId, Guid companyId, string providerKey, CancellationToken cancellationToken)
    {
        var row = await repository.FindAsync(tenantId, companyId, cancellationToken);
        return row is { ConnectionId: { } connectionId } && string.Equals(row.ProviderKey, providerKey, StringComparison.Ordinal)
            ? connectionId
            : null;
    }

    /// <summary>
    /// Que la conexión <paramref name="connectionId"/> del proveedor <paramref name="providerKey"/> facture para la empresa
    /// <paramref name="companyId"/>, con la semántica de hoy de la ruta vieja: si la empresa ya factura con otra conexión que <b>existe</b>,
    /// <see cref="InvoicingMoveOutcome.CompanyTaken"/>; con una que ya no existe, se suelta. Si la conexión facturaba para otra empresa,
    /// esa queda sin proveedor, en la misma transacción. Las facturas abiertas de la conexión que se mueve frenan igual que en la ruta
    /// nueva (409). Una carrera que el índice único detecta sale como 412: la pantalla vieja relee y reintenta.
    /// <paramref name="expectedConnectionVersion"/> es la versión de la configuración de la conexión que quien llama vio (el
    /// <c>If-Match</c> de la ruta vieja): Invoicing no la interpreta, la reenvía al proveedor de la conexión, que la compara contra lo
    /// que relee dentro de la transacción y responde 412 si cambió. <c>null</c>: nadie la pidió.
    /// </summary>
    public async Task<InvoicingMoveOutcome> MoveConnectionAsync(
        Guid tenantId,
        Guid actorId,
        string providerKey,
        Guid connectionId,
        Guid companyId,
        long? expectedConnectionVersion,
        CancellationToken cancellationToken)
    {
        var target = await repository.FindAsync(tenantId, companyId, cancellationToken);
        if (target is { ConnectionId: { } held } && string.Equals(target.ProviderKey, providerKey, StringComparison.Ordinal) && held == connectionId)
        {
            return InvoicingMoveOutcome.Assigned;
        }

        if (target is { ProviderKey: { } heldKey, ConnectionId: { } heldConnection }
            && await ConnectionExistsAsync(tenantId, heldKey, heldConnection, cancellationToken))
        {
            return InvoicingMoveOutcome.CompanyTaken;
        }

        var previous = await repository.FindByConnectionAsync(tenantId, connectionId, cancellationToken);
        List<AssignmentStep> steps = [];
        var releasesTheConnection = previous is not null && previous.CompanyId != companyId;
        if (releasesTheConnection)
        {
            // La versión esperada es de la conexión que se mueve, y la primera escritura del proveedor sobre ella sube su versión: la
            // que la suelta de su empresa anterior (corre antes) es la que la compara; la que la asigna ya no puede, vería la suya.
            steps.Add(new AssignmentStep(previous!.CompanyId, previous, null, null, ExpectedConnectionVersion: expectedConnectionVersion));
        }

        steps.Add(new AssignmentStep(
            companyId,
            target,
            providerKey,
            connectionId,
            CheckOpenInvoices: false,
            ExpectedConnectionVersion: releasesTheConnection ? null : expectedConnectionVersion));
        try
        {
            await writer.ApplyAsync(tenantId, actorId, steps, cancellationToken);
        }
        catch (ResourceConflictException exception) when (exception.Code == InvoicingErrorCodes.AssignmentConnectionTaken)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The connection was assigned to another company while the change was being committed.", exception);
        }

        return InvoicingMoveOutcome.Assigned;
    }

    // Un proveedor que no está registrado no puede decir que la conexión ya no existe: se la trata como viva.
    private async Task<bool> ConnectionExistsAsync(Guid tenantId, string providerKey, Guid connectionId, CancellationToken cancellationToken)
    {
        var provider = InvoiceSupport.FindProvider(providers, providerKey);
        if (provider is null)
        {
            return true;
        }

        return (await provider.ListConnectionsAsync(tenantId, cancellationToken)).Any(connection => connection.Id == connectionId);
    }
}
