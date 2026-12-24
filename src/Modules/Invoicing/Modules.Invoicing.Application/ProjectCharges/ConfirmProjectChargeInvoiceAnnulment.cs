using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>«Ya la anulé en el proveedor», sobre la factura de un cobro.</summary>
public sealed record ConfirmProjectChargeInvoiceAnnulmentCommand(Guid TenantId, Guid ProjectId, Guid ChargeId) : ICommand<InvoiceDto>;

/// <summary>
/// Como <see cref="ConfirmInvoiceAnnulmentHandler"/>: el proveedor primero y el cobro después. Antes de consultarlo pregunta si Proyectos va a
/// dejar soltar la factura (un cobro pagado no). Con la fila ya <c>Annulled</c> y el cobro todavía marcado, sólo reintenta soltarlo.
/// </summary>
public sealed partial class ConfirmProjectChargeInvoiceAnnulmentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingProjectCharges charges,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IEnumerable<IInvoicingProvider> providers,
    IClock clock,
    ProjectChargeInvoiceView view,
    ILogger<ConfirmProjectChargeInvoiceAnnulmentHandler> logger)
    : ICommandHandler<ConfirmProjectChargeInvoiceAnnulmentCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(
        ConfirmProjectChargeInvoiceAnnulmentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await charges.EnsureAccessAsync(command.TenantId, command.ProjectId, command.ChargeId, cancellationToken);
        _ = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();
        var now = clock.UtcNow;

        Invoice row;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await unitOfWork.LockProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);
            var rows = await invoices.ListByProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);
            if (rows.Count == 0)
            {
                throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The project charge has no invoice.");
            }

            foreach (var value in rows)
            {
                value.ExpireIfStale(now);
            }

            row = InvoiceSupport.Current(rows)[0];
            if (row.IsLive)
            {
                if (row.Number is { } number)
                {
                    await charges.EnsureCanReleaseInvoiceAsync(
                        command.TenantId, command.ProjectId, command.ChargeId, number, cancellationToken);
                }

                await InvoiceAnnulmentCheck.AnnulAsync(providers, auditPublisher, executionContext, [row], now, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            else if (row is not { Status: InvoiceStatus.Annulled, Number: not null })
            {
                throw new InvoicingDomainException(InvoicingErrorCodes.InvoiceStateInvalid, "The project charge has no invoice to annul.");
            }
        }

        // Fuera de la transacción: nunca se toman a la vez el candado de este módulo y la escritura del cobro (otro DbContext).
        if (row is { Status: InvoiceStatus.Annulled, Number: not null })
        {
            await TryReleaseAsync(command, row, cancellationToken);
        }

        return await view.ToDtoAsync(command.TenantId, command.ProjectId, row, now, cancellationToken);
    }

    // La anulación ya está guardada: que el cobro no se pueda soltar no hace fallar la petición. Repetir la acción reintenta sólo eso.
    private async Task TryReleaseAsync(
        ConfirmProjectChargeInvoiceAnnulmentCommand command, Invoice row, CancellationToken cancellationToken)
    {
        try
        {
            await charges.ReleaseInvoiceAsync(command.TenantId, command.ProjectId, command.ChargeId, row.Number!, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogReleaseFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Releasing the project charge failed ({ExceptionType}) after its invoice was annulled; the annulment stays saved.")]
    private static partial void LogReleaseFailed(ILogger logger, string exceptionType);
}
