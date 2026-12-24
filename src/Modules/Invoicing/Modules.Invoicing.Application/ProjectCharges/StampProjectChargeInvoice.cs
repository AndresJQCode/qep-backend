using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Reintenta el envío a la DIAN de la factura de un cobro ya creada.</summary>
public sealed record StampProjectChargeInvoiceCommand(Guid TenantId, Guid ProjectId, Guid ChargeId) : ICommand<InvoiceDto>;

/// <summary>Como <see cref="StampInvoiceHandler"/>, con el candado del cobro: el HTTP a la DIAN corre dentro, a propósito, porque no hay un
/// reclamo persistido del sellado.</summary>
public sealed class StampProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingProjectCharges charges,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IClock clock,
    ProjectChargeInvoiceView view) : ICommandHandler<StampProjectChargeInvoiceCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(StampProjectChargeInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        var key = new InvoicingProjectChargeKey(command.TenantId, command.ProjectId, command.ChargeId);
        await charges.EnsureAccessAsync(key, cancellationToken);
        _ = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();

        Invoice row;
        var now = clock.UtcNow;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await unitOfWork.LockProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);
            row = (await invoices.ListByProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken))
                .Where(value => value.IsLive)
                .OrderByDescending(value => value.CreatedAt)
                .FirstOrDefault()
                ?? throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The project charge has no current invoice.");
            await InvoiceTaxSubmission.SubmitAsync(providers, row, now, cancellationToken);

            // La DIAN ya contestó y no se deshace: guardar su respuesta no depende de que el llamador siga ahí.
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }

        return await view.ToDtoAsync(key, row, now, cancellationToken);
    }
}
