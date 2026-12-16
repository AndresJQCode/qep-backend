using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>POST …/orders/{orderId}/siigo-invoice/annulment</c> (<c>siigo.invoice.issue</c>), sin cuerpo: «Ya la anulé en Siigo».
/// Devuelve las filas actuales del pedido, la del pedido primero.</summary>
public sealed record ConfirmSiigoAnnulmentCommand(Guid TenantId, Guid OrderId) : ICommand<IReadOnlyList<SiigoInvoiceDto>>;

/// <summary>
/// 422: no se pudo confirmar la anulación y no cambió nada. <paramref name="code"/> es <c>siigo.invoice.annulment_unverifiable</c> (una
/// factura sin resolver o sin id de Siigo), <c>siigo.invoice.not_annulled</c> o <c>siigo.invoice.annulment_unclear</c> (respuesta no
/// reconocida o contradictoria). <c>details</c> dice cuál factura (<c>kind</c> y <c>number</c>), para que la pantalla la nombre.
/// </summary>
public sealed class SiigoAnnulmentRejectedException(string code, string kind, string? number)
    : DomainException(code, "The annulment of the Siigo invoice could not be confirmed; nothing changed."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { kind, number },
    };
}

/// <summary>La fachada de la ruta vieja: autoriza y confirma la anulación Facturación electrónica (<see cref="ISiigoInvoicing"/>).</summary>
public sealed class ConfirmSiigoAnnulmentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing)
    : ICommandHandler<ConfirmSiigoAnnulmentCommand, IReadOnlyList<SiigoInvoiceDto>>
{
    public async Task<IReadOnlyList<SiigoInvoiceDto>> HandleAsync(
        ConfirmSiigoAnnulmentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        return await invoicing.ConfirmAnnulmentAsync(command.TenantId, command.OrderId, cancellationToken);
    }
}
