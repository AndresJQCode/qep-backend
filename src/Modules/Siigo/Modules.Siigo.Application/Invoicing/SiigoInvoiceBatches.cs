using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Siigo.Application.CallFailures;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>La forma de pago que quien factura eligió para un comprobante, en la factura de ese tipo (<c>Order</c> por defecto).</summary>
public sealed record SiigoPaymentChoice(string? Kind, Guid ProofId, string? SiigoPaymentTypeId);

/// <summary>
/// La forma de cada forma de pago elegida: son las claves del 422 de la ruta. Es a propósito una segunda copia de
/// <c>InvoicePaymentInputRules</c> (Facturación electrónica, que Siigo no ve): las claves del cuerpo son otras. La ruta vieja valida con
/// ésta y el gateway vuelve a validar con aquélla, así que tienen que aceptar lo mismo: lo exige
/// <c>PaymentChoiceRulesParityTests.TheOldAndTheNewRulesAgree</c>. Se va con la ruta vieja.
/// </summary>
internal static class SiigoPaymentChoiceRules
{
    public static void Configure(InlineValidator<SiigoPaymentChoice> payment)
    {
        payment.RuleFor(value => value.Kind).Must(SiigoInvoiceSupport.IsKind);
        payment.RuleFor(value => value.ProofId).NotEmpty();
        payment.RuleFor(value => value.SiigoPaymentTypeId)
            .NotEmpty().MaximumLength(SiigoSettings.IdMaxLength);
    }
}

/// <summary>Cuántos pedidos de una tanda están en un estado. BFF (spec 2026-11-24 §5): viajan los seis, en orden fijo e incluso en cero,
/// para que la pantalla no tenga que conocer el enum del backend para dibujar el que falta.</summary>
public sealed record SiigoInvoiceBatchStatusCountDto(string Status, int Count);

/// <summary>Una tanda de facturación con Siigo y el avance de cada pedido. BFF: <c>status</c> es <c>InProgress</c> o <c>Finished</c>, para que
/// la pantalla sepa cuándo dejar de consultar; <c>statusCounts</c> trae los seis estados contados para pintar el resumen sin recorrer los
/// ítems (<c>invoiced</c>, <c>skipped</c> y <c>failed</c> se quedan porque la pantalla publicada los lee). Todo sale del estado
/// <b>efectivo</b> de cada pedido (spec 2026-11-24 §2): uno que quedó por confirmar sigue a su factura, así que una tanda <c>Finished</c>
/// puede mostrar uno <c>Sending</c> porque otra lo está reenviando. Es <c>Finished</c> cuando la tanda quedó cerrada o cuando ningún pedido
/// guardado le queda por procesar, y <c>finishedAt</c> siempre viene en una <c>Finished</c>: en una que quedó sin cerrar es la hora del
/// último pedido resuelto (la hora de lectura que da Facturación electrónica). Nunca lleva la petición a Siigo, la clave ni sus
/// mensajes.</summary>
public sealed record SiigoInvoiceBatchDto(
    Guid Id,
    string Status,
    int Total,
    int Invoiced,
    int Skipped,
    int Failed,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<SiigoInvoiceBatchItemDto> Items,
    IReadOnlyList<SiigoInvoiceBatchStatusCountDto> StatusCounts);

/// <summary>
/// Un pedido de una tanda como la pantalla lo dibuja (spec 2026-11-24 §5). <paramref name="Status"/> y <paramref name="ErrorCode"/> son
/// los efectivos. <paramref name="OrderNumber"/> y <paramref name="CustomerName"/> son los de <c>/orders</c>, leídos al momento (<c>null</c>
/// si el pedido no es del tenant): la pantalla de tandas no tiene las filas del listado. <paramref name="SiigoErrors"/> son los códigos que
/// contestó Siigo, en lista para que la pantalla no parta texto, y nunca sus mensajes; van vacíos en uno por confirmar cuyo
/// <paramref name="ErrorCode"/> no es el de su fila (el motivo de un reenvío que no salió), para no mezclar dos intentos.
/// <paramref name="Missing"/> trae, para un pedido
/// saltado por <c>siigo.invoice.not_ready</c>, los códigos de lo que le faltaba (la pantalla los traduce igual que los del <c>preview</c>).
/// <paramref name="OrderMarkFailed"/> avisa que la factura existe pero el pedido no se pudo marcar; en uno que quedó por confirmar se
/// calcula al leer el detalle y en uno cuya factura se anuló en Siigo va en <c>false</c>. <paramref name="CanResend"/>,
/// <paramref name="CanResolve"/> y <paramref name="MissingAvailableAt"/> (desde cuándo se acepta «No existe», si todavía hay que esperar)
/// van calculados porque la pantalla no ve desde cuándo se está mandando ni el reloj de 24 horas. <paramref name="CanResend"/> va en
/// <c>false</c> mientras una tanda sin terminar tenga el pedido (otra respondería 409), aunque este ítem siga por confirmar.
/// <paramref name="CanResolveMissing"/> es <paramref name="CanResolve"/> con la misma salvedad: «No existe» respondería 409, «Existe» no.
/// </summary>
public sealed record SiigoInvoiceBatchItemDto(
    Guid OrderId,
    int Position,
    string? OrderNumber,
    string? CustomerName,
    string Status,
    string? ErrorCode,
    IReadOnlyList<string> SiigoErrors,
    Guid? InvoiceId,
    string? InvoiceNumber,
    IReadOnlyList<string> Missing,
    bool OrderMarkFailed,
    bool CanResend,
    bool CanResolve,
    DateTimeOffset? MissingAvailableAt,
    bool CanResolveMissing = false);

/// <summary>Una tanda en la lista (spec 2026-11-24 §5). BFF: <paramref name="StatusCounts"/> trae los seis estados efectivos, incluso en
/// cero, así la pantalla pinta el avance de cada fila sin pedir el detalle. <paramref name="Status"/> y <paramref name="FinishedAt"/> salen
/// igual que en el detalle.</summary>
public sealed record SiigoInvoiceBatchSummaryDto(
    Guid Id,
    string Status,
    int Total,
    IReadOnlyList<SiigoInvoiceBatchStatusCountDto> StatusCounts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt);

/// <summary>Las tandas del tenant, de la más nueva a la más vieja. <paramref name="Total"/> las cuenta todas, para el paginador.</summary>
public sealed record SiigoInvoiceBatchPageDto(
    IReadOnlyList<SiigoInvoiceBatchSummaryDto> Items, int Total, int Page, int PageSize);

/// <summary><c>POST …/siigo/invoice-batches</c> (<c>siigo.invoice.issue</c>). <paramref name="Payments"/> es opcional y sólo vale en una
/// tanda de un pedido: las formas de pago son por comprobante de ese pedido.</summary>
public sealed record CreateSiigoInvoiceBatchCommand(
    Guid TenantId, IReadOnlyList<Guid>? OrderIds, IReadOnlyList<SiigoPaymentChoice>? Payments = null) : ICommand<SiigoInvoiceBatchDto>;

/// <summary>409 <c>siigo.invoice_batch.order_in_progress</c>: esos pedidos ya están en una tanda sin terminar; <c>details.orderIds</c>
/// le dice a la pantalla cuáles.</summary>
public sealed class SiigoInvoiceBatchOrderInProgressException(IReadOnlyList<Guid> orderIds)
    : ResourceConflictException(SiigoErrorCodes.InvoiceBatchOrderInProgress, "An order is already in an unfinished invoice batch."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { orderIds },
    };
}

/// <summary>La forma del cuerpo (422 <c>validation.failed</c> con el campo en camelCase): entre 1 y 50 pedidos, sin vacíos ni repetidos;
/// las formas de pago, con las reglas del comando de emisión y un solo pedido.</summary>
public sealed class CreateSiigoInvoiceBatchValidator : AbstractValidator<CreateSiigoInvoiceBatchCommand>
{
    /// <summary>Pedidos por tanda; el mismo tope que aplica Facturación electrónica.</summary>
    private const int MaxItems = 50;

    public CreateSiigoInvoiceBatchValidator()
    {
        RuleFor(command => command.OrderIds)
            .NotNull()
            .Must(ids => ids is { Count: >= 1 and <= MaxItems })
            .WithMessage($"A batch holds between 1 and {MaxItems} orders.")
            .Must(ids => ids is null || (ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count))
            .WithMessage("The orders of a batch are required and cannot repeat.");
        RuleForEach(command => command.Payments).NotNull().ChildRules(SiigoPaymentChoiceRules.Configure);
        RuleFor(command => command.Payments)
            .Must((command, payments) => payments is not { Count: > 0 } || command.OrderIds is { Count: 1 })
            .WithMessage("Payment choices only travel with a batch of a single order.");
    }
}

/// <summary>
/// La fachada de la ruta vieja de crear una tanda (spec 2026-12-15): autoriza y valida como siempre (mismas claves del 422) y la crea
/// Facturación electrónica por <see cref="ISiigoInvoicing"/>.
/// </summary>
public sealed class CreateSiigoInvoiceBatchHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing,
    IValidator<CreateSiigoInvoiceBatchCommand> validator) : ICommandHandler<CreateSiigoInvoiceBatchCommand, SiigoInvoiceBatchDto>
{
    public async Task<SiigoInvoiceBatchDto> HandleAsync(CreateSiigoInvoiceBatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await invoicing.CreateBatchAsync(command.TenantId, command.OrderIds!, command.Payments, cancellationToken);
    }
}

/// <summary><c>GET …/siigo/invoice-batches/{batchId}</c> (<c>siigo.invoice.issue</c>).</summary>
public sealed record GetSiigoInvoiceBatchQuery(Guid TenantId, Guid BatchId) : IQuery<SiigoInvoiceBatchDto>;

/// <summary>El avance de una tanda. De otro tenant es 404 como si no existiera (la doble capa ya dio 403 si el tenant de la ruta no es el del
/// llamador). Lo lee Facturación electrónica.</summary>
public sealed class GetSiigoInvoiceBatchHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing)
    : IQueryHandler<GetSiigoInvoiceBatchQuery, SiigoInvoiceBatchDto>
{
    public async Task<SiigoInvoiceBatchDto> HandleAsync(GetSiigoInvoiceBatchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, query.TenantId, cancellationToken);
        return await invoicing.GetBatchAsync(query.TenantId, query.BatchId, cancellationToken);
    }
}

/// <summary><c>GET …/siigo/invoice-batches?page&amp;pageSize</c> (<c>siigo.invoice.issue</c>). Los dos llegan como texto: un valor ilegible
/// es 422 <c>validation.failed</c> con su campo, como en las fallas de Siigo.</summary>
public sealed record ListSiigoInvoiceBatchesQuery(Guid TenantId, string? Page, string? PageSize) : IQuery<SiigoInvoiceBatchPageDto>;

public sealed class ListSiigoInvoiceBatchesValidator : AbstractValidator<ListSiigoInvoiceBatchesQuery>
{
    public ListSiigoInvoiceBatchesValidator()
    {
        RuleFor(query => query.Page)
            .Must(value => ListSiigoCallFailuresQueryParser.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.Page))
            .WithMessage("The page must be a whole number.");
        RuleFor(query => query.PageSize)
            .Must(value => ListSiigoCallFailuresQueryParser.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.PageSize))
            .WithMessage("The page size must be a whole number.");
    }
}

/// <summary>
/// Spec 2026-11-24 §5: todas las tandas del tenant, no sólo las propias, como el <c>GET</c> por id. En orden: tenant, permiso y módulo
/// (403, nunca 404); la forma (422). La lista la arma Facturación electrónica.
/// </summary>
public sealed class ListSiigoInvoiceBatchesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing,
    IValidator<ListSiigoInvoiceBatchesQuery> validator) : IQueryHandler<ListSiigoInvoiceBatchesQuery, SiigoInvoiceBatchPageDto>
{
    public async Task<SiigoInvoiceBatchPageDto> HandleAsync(ListSiigoInvoiceBatchesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, query.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        return await invoicing.ListBatchesAsync(query.TenantId, query.Page, query.PageSize, cancellationToken);
    }
}
