using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Resolver una factura sin certeza (<c>invoicing.invoice.issue</c>). <paramref name="Outcome"/> es <c>exists</c> (con
/// <paramref name="Number"/>) o <c>missing</c>.</summary>
public sealed record ResolveInvoiceCommand(Guid TenantId, Guid OrderId, string? Kind, string? Outcome, string? Number)
    : ICommand<InvoiceDto>;

public sealed class ResolveInvoiceValidator : AbstractValidator<ResolveInvoiceCommand>
{
    public const string Exists = "exists";
    public const string Missing = "missing";

    public ResolveInvoiceValidator()
    {
        RuleFor(command => command.Kind).Must(InvoiceSupport.IsKind);
        RuleFor(command => command.Outcome)
            .Must(value => value is Exists or Missing);
        RuleFor(command => command.Number)
            .NotEmpty().When(command => command.Outcome == Exists)
            .MaximumLength(Invoice.NumberMaxLength);
    }
}

/// <summary>
/// Una factura de la que no hay certeza la resuelve una persona que miró en el proveedor, sin esperar a que pasen las 24 horas: una
/// <c>Unknown</c>, o una <c>Pending</c> que no se esté mandando (<c>invoicing.invoice.state_invalid</c> si no). <c>exists</c> con el número: la
/// fila queda <c>Created</c> y el pedido se marca con ese número (si no se puede, la resolución queda guardada y la respuesta avisa con
/// <c>orderMarkFailed</c>, salvo con el pedido en una tanda). <c>missing</c>: la fila pasa a <c>Failed</c> y el pedido queda libre para
/// facturar de nuevo; antes del plazo de espera del proveedor de la fila desde el último envío sin respuesta es 422
/// <c>invoicing.invoice.resolve_too_early</c>, también en una <c>Unknown</c>. Al declarar que no existe la del pedido, la de flete sin
/// resolver (<c>Pending</c> o <c>Unknown</c>) se descarta en el mismo guardado, porque nunca salió; al declarar que existe, no se toca. La de
/// flete no se resuelve, ni <c>exists</c> ni <c>missing</c>, mientras la del pedido siga abierta (<c>Pending</c> o <c>Unknown</c>): nunca
/// salió (422 <c>invoicing.invoice.state_invalid</c>). Con la del pedido facturada, rechazada o descartada, sí. Mientras una tanda tenga el
/// pedido (ítem <c>Pending</c> o <c>Sending</c>), <c>missing</c> es 409 <c>invoicing.batch.order_in_progress</c>; <c>exists</c> sí
/// se acepta, porque no manda nada. Audita quién la resolvió, cómo y desde qué estado.
/// </summary>
public sealed partial class ResolveInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingOrders orders,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    IValidator<ResolveInvoiceCommand> validator,
    IInvoiceBatchRepository batches,
    IEnumerable<IInvoicingProvider> providers,
    InvoicingStoredCodes codes,
    ILogger<ResolveInvoiceHandler> logger) : ICommandHandler<ResolveInvoiceCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(ResolveInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var memberId = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();
        var kind = InvoiceSupport.ParseKind(command.Kind);
        var now = clock.UtcNow;

        Invoice row;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await unitOfWork.LockOrderAsync(command.OrderId, cancellationToken);
            var rows = await invoices.ListByOrderAsync(command.TenantId, command.OrderId, cancellationToken);
            row = rows
                .Where(value => value.Kind == kind && value.IsLive)
                .OrderByDescending(value => value.CreatedAt)
                .FirstOrDefault()
                ?? throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The order has no current invoice of that kind.");

            // La transición perezosa va primero: una Pending de más del plazo seguro de su proveedor es Unknown aunque nadie la haya leído.
            row.ExpireIfStale(now);
            var fromStatus = row.Status.ToString();
            if (InvoiceSupport.IsFreightWaitingForTheOrder(row, rows))
            {
                throw new InvoicingDomainException(
                    InvoicingErrorCodes.InvoiceStateInvalid,
                    "The freight invoice has not been sent: resolve it only after the order invoice is settled.");
            }

            if (command.Outcome == ResolveInvoiceValidator.Exists)
            {
                row.ResolveExists(command.Number!, now);
            }
            else
            {
                // Una tanda ya tiene el pedido: declarar que no existe soltaría esta fila y el worker armaría otra factura con otra
                // clave, en vez de reenviar la misma. Si la primera sí existía en el proveedor, quedaría duplicada.
                if (await batches.FindOpenBatchIdAsync(command.TenantId, command.OrderId, cancellationToken) is not null)
                {
                    throw new InvoiceBatchOrderInProgressException([command.OrderId]);
                }

                row.ResolveMissing(now);
                if (row.Kind == InvoiceKind.Order)
                {
                    DiscardFreightThatNeverLeft(rows, now);
                }
            }

            InvoiceSupport.Audit(
                auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceResolved, now, command.Outcome, fromStatus);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // «exists» marca el pedido con ese número, quien la resolvió.
        if (row.Kind == InvoiceKind.Order && row.Status == InvoiceStatus.Created)
        {
            await TryMarkAsync(row, memberId, cancellationToken);
        }

        return await InvoiceSavedRead.ToDtoAsync(batches, orders, providers, codes, row, now, logger, cancellationToken);
    }

    // La resolución ya está guardada y repetirla respondería 422 (la fila ya es Created): que el pedido no se pueda marcar (anulado,
    // marcado a mano, otra escritura que ganó, la base caída) no hace fallar la petición. La respuesta lee la marca y avisa con
    // orderMarkFailed, salvo que una tanda tenga el pedido; «Generar» reintenta sólo la marca. El log lleva sólo el tipo de la excepción.
    private async Task TryMarkAsync(Invoice row, Guid memberId, CancellationToken cancellationToken)
    {
        try
        {
            await orders.MarkInvoicedAsync(
                row.TenantId, row.OrderId, row.ProviderKey, row.Number!, InvoiceSupport.ExternalIdOf(row), memberId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogMarkFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Marking the order failed ({ExceptionType}) after its invoice was resolved as existing; the resolution stays saved.")]
    private static partial void LogMarkFailed(ILogger logger, string exceptionType);

    // La de flete sólo sale después de que la del pedido existe, y acá la del pedido estaba sin resolver: la de flete sin resolver nunca
    // salió, aunque tenga anotado un envío sin respuesta o ya haya pasado a Unknown. Si siguiera viva, bloquearía el pedido.
    private static void DiscardFreightThatNeverLeft(IEnumerable<Invoice> rows, DateTimeOffset now)
    {
        foreach (var freight in rows.Where(value => value.Kind == InvoiceKind.Freight && value.IsOpen))
        {
            freight.MarkFailed(
                InvoicingErrorCodes.InvoiceOrderRejected, "The order invoice was declared missing, so the freight invoice was not sent.", now);
        }
    }
}
