using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>POST …/orders/{orderId}/siigo-invoice/resolve</c> (<c>siigo.invoice.issue</c>). <paramref name="Outcome"/> es <c>exists</c>
/// (con <paramref name="Number"/>) o <c>missing</c>.</summary>
public sealed record ResolveSiigoInvoiceCommand(Guid TenantId, Guid OrderId, string? Kind, string? Outcome, string? Number)
    : ICommand<SiigoInvoiceDto>;

public sealed class ResolveSiigoInvoiceValidator : AbstractValidator<ResolveSiigoInvoiceCommand>
{
    public const string Exists = "exists";
    public const string Missing = "missing";

    /// <summary>El mismo tope del número que guarda la factura.</summary>
    private const int NumberMaxLength = 50;

    public ResolveSiigoInvoiceValidator()
    {
        RuleFor(command => command.Kind).Must(SiigoInvoiceSupport.IsKind);
        RuleFor(command => command.Outcome)
            .Must(value => value is Exists or Missing);
        RuleFor(command => command.Number)
            .NotEmpty().When(command => command.Outcome == Exists)
            .MaximumLength(NumberMaxLength);
    }
}

/// <summary>La fachada de la ruta vieja: autoriza, valida y resuelve Facturación electrónica (<see cref="ISiigoInvoicing"/>).</summary>
public sealed class ResolveSiigoInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing,
    IValidator<ResolveSiigoInvoiceCommand> validator) : ICommandHandler<ResolveSiigoInvoiceCommand, SiigoInvoiceDto>
{
    public async Task<SiigoInvoiceDto> HandleAsync(ResolveSiigoInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await invoicing.ResolveAsync(
            command.TenantId, command.OrderId, command.Kind, command.Outcome, command.Number, cancellationToken);
    }
}
