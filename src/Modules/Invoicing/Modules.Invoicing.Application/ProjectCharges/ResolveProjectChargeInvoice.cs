using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Resolver la factura sin certeza de un cobro. <paramref name="Outcome"/> es <c>exists</c> (con <paramref name="Number"/>) o
/// <c>missing</c>.</summary>
public sealed record ResolveProjectChargeInvoiceCommand(Guid TenantId, Guid ProjectId, Guid ChargeId, string? Outcome, string? Number)
    : ICommand<InvoiceDto>;

public sealed class ResolveProjectChargeInvoiceValidator : AbstractValidator<ResolveProjectChargeInvoiceCommand>
{
    /// <summary>El tope del número de factura de un cobro (<c>ProjectCharge.InvoiceNumberMaxLength</c>, que este módulo no ve): con el de un
    /// pedido, la marca fallaría siempre.</summary>
    public const int NumberMaxLength = 40;

    public ResolveProjectChargeInvoiceValidator()
    {
        RuleFor(command => command.Outcome)
            .Must(value => value is ResolveInvoiceValidator.Exists or ResolveInvoiceValidator.Missing);
        RuleFor(command => command.Number)
            .NotEmpty().When(command => command.Outcome == ResolveInvoiceValidator.Exists)
            .MaximumLength(NumberMaxLength);
    }
}

/// <summary>Como <see cref="ResolveInvoiceHandler"/>: <c>exists</c> deja la fila <c>Created</c> y marca el cobro; <c>missing</c> la deja
/// <c>Failed</c> y el cobro queda cobrable. Si la marca falla la resolución queda guardada y la respuesta avisa con
/// <c>orderMarkFailed</c>.</summary>
public sealed partial class ResolveProjectChargeInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingProjectCharges charges,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    IValidator<ResolveProjectChargeInvoiceCommand> validator,
    ProjectChargeInvoiceView view,
    ILogger<ResolveProjectChargeInvoiceHandler> logger) : ICommandHandler<ResolveProjectChargeInvoiceCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(ResolveProjectChargeInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await charges.EnsureAccessAsync(command.TenantId, command.ProjectId, command.ChargeId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        _ = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();
        var now = clock.UtcNow;

        Invoice row;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await unitOfWork.LockProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken);
            row = (await invoices.ListByProjectChargeAsync(command.TenantId, command.ChargeId, cancellationToken))
                .Where(value => value.IsLive)
                .OrderByDescending(value => value.CreatedAt)
                .FirstOrDefault()
                ?? throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The project charge has no current invoice.");

            // La transición perezosa va primero, como en la de un pedido.
            row.ExpireIfStale(now);
            var fromStatus = row.Status.ToString();
            if (command.Outcome == ResolveInvoiceValidator.Exists)
            {
                row.ResolveExists(command.Number!, now);
            }
            else
            {
                row.ResolveMissing(now);
            }

            InvoiceSupport.Audit(
                auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceResolved, now, command.Outcome, fromStatus);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (row.Status == InvoiceStatus.Created)
        {
            await TryMarkAsync(command, row, cancellationToken);
        }

        return await view.ToDtoAsync(command.TenantId, command.ProjectId, row, now, cancellationToken);
    }

    // La resolución ya está guardada: que el cobro no se pueda marcar no hace fallar la petición; «Emitir» reintenta sólo la marca.
    private async Task TryMarkAsync(ResolveProjectChargeInvoiceCommand command, Invoice row, CancellationToken cancellationToken)
    {
        try
        {
            await charges.MarkInvoicedAsync(
                command.TenantId, command.ProjectId, command.ChargeId, row.Number!, row.CreatedAt, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogMarkFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Marking the project charge failed ({ExceptionType}) after its invoice was resolved as existing; the resolution stays saved.")]
    private static partial void LogMarkFailed(ILogger logger, string exceptionType);
}
