using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>POST …/orders/{orderId}/siigo-invoice/stamp?kind=</c> (<c>siigo.invoice.issue</c>): reintenta el envío a la DIAN de una
/// factura ya creada. <paramref name="Kind"/> es <c>Order</c> por defecto.</summary>
public sealed record StampSiigoInvoiceCommand(Guid TenantId, Guid OrderId, string? Kind) : ICommand<SiigoInvoiceDto>;

public sealed class StampSiigoInvoiceValidator : AbstractValidator<StampSiigoInvoiceCommand>
{
    public StampSiigoInvoiceValidator() =>
        RuleFor(command => command.Kind).Must(SiigoInvoiceSupport.IsKind);
}

/// <summary>La fachada de la ruta vieja: autoriza, valida y sella Facturación electrónica (<see cref="ISiigoInvoicing"/>).</summary>
public sealed class StampSiigoInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing,
    IValidator<StampSiigoInvoiceCommand> validator) : ICommandHandler<StampSiigoInvoiceCommand, SiigoInvoiceDto>
{
    public async Task<SiigoInvoiceDto> HandleAsync(StampSiigoInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await invoicing.StampAsync(command.TenantId, command.OrderId, command.Kind, cancellationToken);
    }
}
