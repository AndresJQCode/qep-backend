using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Emitir la factura electrónica de un cobro de proyecto (<c>invoicing.invoice.issue</c> y el permiso de cobros). Sin cuerpo.</summary>
public sealed record IssueProjectChargeInvoiceCommand(Guid TenantId, Guid ProjectId, Guid ChargeId) : ICommand<InvoiceDto>;

/// <summary>
/// Orden (spec 2026-12-23, tarjeta 677): tenant, permisos y módulo (403) y el cobro (404) → transacción y candado del cobro → sus filas.
/// <list type="bullet">
/// <item><description>Con una viva se retoma sin leer la foto: una <c>Pending</c> que nadie manda se reenvía con los <b>mismos bytes</b> y la
/// <b>misma clave</b>; una en camino o <c>Unknown</c> se devuelve; una ya creada no llama al proveedor y sólo repite la marca.</description></item>
/// <item><description>Sin viva se lee la foto una sola vez, y todo lo que sigue (lo que falta, la preparación que puede crear el cliente, el
/// cuadre sin tolerancia y la versión que guarda la fila) sale de ella.</description></item>
/// </list>
/// El envío va fuera del candado, con la fila ya guardada, y desde ahí no se cancela con el token del llamador: cerrar la pestaña no pierde la
/// respuesta. La factura se guarda primero y el cobro se marca después: si la marca falla la petición no falla, la respuesta lo avisa con
/// <c>orderMarkFailed</c> y repetir reintenta sólo la marca.
/// </summary>
public sealed partial class IssueProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingProjectCharges charges,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    ProjectChargeInvoiceReader reader,
    ProjectChargeInvoiceView view,
    ILogger<IssueProjectChargeInvoiceHandler> logger) : ICommandHandler<IssueProjectChargeInvoiceCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(IssueProjectChargeInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await charges.EnsureAccessAsync(command.TenantId, command.ProjectId, command.ChargeId, cancellationToken);
        var memberId = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();

        var (row, send) = await PrepareAsync(command, memberId, cancellationToken);
        if (send)
        {
            await SendAsync(command, row);
            cancellationToken = CancellationToken.None;
        }

        if (row is { Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected, Number: not null })
        {
            await TryMarkAsync(command, row);
        }

        return await view.ToDtoAsync(command.TenantId, command.ProjectId, row, clock.UtcNow, cancellationToken);
    }

    // El tramo con el candado: decide, arma y guarda la fila Pending con su reclamo. Devuelve además si hay que mandarla.
    private async Task<(Invoice Row, bool Send)> PrepareAsync(
        IssueProjectChargeInvoiceCommand command, Guid memberId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);

        var rows = await invoices.ListByProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);
        var expired = rows.Count(value => value.ExpireIfStale(now));
        var live = rows.Where(value => value.IsLive).OrderByDescending(value => value.CreatedAt).FirstOrDefault();

        var (row, send) = live is not null
            ? (live, await ResumeAsync(command.TenantId, live, now, cancellationToken))
            : (await BuildNewAsync(command, memberId, now, cancellationToken), true);

        if (expired > 0 || send)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (row, send);
    }

    private async Task<bool> ResumeAsync(Guid tenantId, Invoice row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (row.Status != InvoiceStatus.Pending)
        {
            return false;
        }

        await InvoiceSupport.ProviderOf(providers, row.ProviderKey)
            .EnsureConnectionUsableAsync(tenantId, row.ConnectionId, cancellationToken);
        if (row.IsBeingSent(now))
        {
            return false;
        }

        if (row.RecoverInterruptedSend(now))
        {
            InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
        }

        row.BeginSend(now);
        return true;
    }

    private async Task<Invoice> BuildNewAsync(
        IssueProjectChargeInvoiceCommand command, Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = command.TenantId;
        var charge = await charges.GetAsync(tenantId, command.ProjectId, command.ChargeId, cancellationToken);
        if (charge.Blockers.Count > 0)
        {
            throw new ProjectChargeNotInvoiceableException(charge.Missing);
        }

        if (charge.CompanyId is not { } companyId)
        {
            throw InvoiceSupport.NoCompany();
        }

        // El compartido de la asignación antes de leerla, hasta el commit de la fila Pending: como en la emisión de un pedido.
        await unitOfWork.HoldCompanyAssignmentAsync(tenantId, companyId, cancellationToken);
        // La misma lista y la misma comparación de la vista previa, antes de escribir nada en el proveedor.
        EnsureNothingIsMissing(await reader.ReadAsync(tenantId, charge, cancellationToken));

        var (providerKey, connectionId) =
            await InvoiceSupport.FindAssignedAsync(assignments, tenantId, companyId, cancellationToken)
            ?? throw InvoiceSupport.NoConnection();
        var provider = InvoiceSupport.ProviderOf(providers, providerKey);
        var preparation = await provider.PrepareProjectChargeAsync(
            new ProjectChargePreparationRequest(tenantId, connectionId, charge, InvoicePreparationMode.Issue), cancellationToken);
        var draft = preparation switch
        {
            InvoicePreparation.Ready built => built.Drafts.Single(),
            InvoicePreparation.NotReady notReady => throw new InvoiceNotReadyException(notReady.Missing),
            InvoicePreparation.TotalsMismatch mismatch => throw new InvoiceTotalsMismatchException(mismatch.QepTotal, mismatch.ComputedTotal),
            InvoicePreparation.Refused refused => throw InvoiceSupport.RefusedBy(refused.Reason),
            _ => throw new InvalidOperationException("Unknown preparation."),
        };
        var computed = draft.Detail.Lines.Sum(line => line.Base + line.TaxAmount);
        if (computed != charge.Total)
        {
            throw new InvoiceTotalsMismatchException(charge.Total, computed);
        }

        var row = Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(),
            tenantId,
            provider.Key,
            connectionId,
            command.ChargeId,
            draft.Payload,
            charge.Version,
            memberId,
            now,
            provider.Timings);
        // El reclamo nace con la fila: otro «Emitir» que espere el candado la ve en camino y no la manda de nuevo.
        row.BeginSend(now);
        invoices.Add(row);
        return row;
    }

    // En el orden de precedencia del spec §2.8: sin con qué facturar, conexión inutilizable, datos que faltan y, al final, el descuadre.
    private static void EnsureNothingIsMissing(ProjectChargeInvoiceReading reading)
    {
        bool Has(string code) => reading.Missing.Any(value => value.Code == code);

        if (Has(InvoicingErrorCodes.InvoiceNoConnection))
        {
            throw InvoiceSupport.NoConnection();
        }

        if (Has(InvoicingErrorCodes.InvoiceCurrencyUnsupported))
        {
            throw InvoiceSupport.RefusedBy(InvoicePreparationRefusal.CurrencyUnsupported);
        }

        if (Has(InvoicingErrorCodes.ConnectionUnavailable))
        {
            throw new InvoicingConnectionUnavailableException("The invoicing connection of the company cannot be used.");
        }

        var data = reading.Missing.Where(value => value.Code != InvoicingErrorCodes.InvoiceTotalsMismatch).ToList();
        if (data.Count > 0)
        {
            throw new InvoiceNotReadyException(data);
        }

        if (reading.TotalsMismatch is { } mismatch)
        {
            throw new InvoiceTotalsMismatchException(mismatch.QepTotal, mismatch.ComputedTotal);
        }
    }

    // El tramo sin candado: el envío y su resultado, sin el token del llamador.
    private async Task SendAsync(IssueProjectChargeInvoiceCommand command, Invoice row)
    {
        var sender = new InvoiceSender(providers, unitOfWork, auditPublisher, executionContext, clock);
        InvoiceSendResult result;
        try
        {
            result = await sender.PostAsync(row, [], CancellationToken.None);
        }
        catch (InvoicingConnectionUnavailableException)
        {
            // No salió nada hacia el proveedor: se suelta el reclamo para no dejar el cobro «en envío» hasta que venza.
            row.MarkTransient(null, clock.UtcNow);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            throw;
        }

        await sender.RecordAsync(
            row,
            result,
            async token => await charges.GetVersionAsync(command.TenantId, command.ProjectId, command.ChargeId, token) != row.OrderVersion,
            clock.UtcNow,
            CancellationToken.None);
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    // La factura ya existe en el proveedor: que el cobro no se pueda marcar no la deshace. El log lleva sólo el tipo de la excepción.
    private async Task TryMarkAsync(IssueProjectChargeInvoiceCommand command, Invoice row)
    {
        try
        {
            await charges.MarkInvoicedAsync(
                command.TenantId, command.ProjectId, command.ChargeId, row.Number!, row.CreatedAt, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogMarkFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Marking the project charge failed ({ExceptionType}) after its invoice was created; the invoice stays saved.")]
    private static partial void LogMarkFailed(ILogger logger, string exceptionType);
}
