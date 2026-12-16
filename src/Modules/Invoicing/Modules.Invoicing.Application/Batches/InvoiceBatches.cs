using System.Globalization;
using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Cuántos pedidos de una tanda están en un estado. BFF (spec 2026-11-24 §5): viajan los seis, en orden fijo e incluso en cero,
/// para que la pantalla no tenga que conocer el enum del backend para dibujar el que falta.</summary>
public sealed record InvoiceBatchStatusCountDto(string Status, int Count)
{
    public static IReadOnlyList<InvoiceBatchStatusCountDto> From(IReadOnlyCollection<InvoiceBatchItemState> states) =>
        [
            .. InvoiceBatchItemState.CountOrder.Select(status =>
                new InvoiceBatchStatusCountDto(status.ToString(), states.Count(state => state.Status == status))),
        ];
}

/// <summary>Una tanda de facturación y el avance de cada pedido. BFF: <c>status</c> es <c>InProgress</c> o <c>Finished</c>, para que
/// la pantalla sepa cuándo dejar de consultar; <c>statusCounts</c> trae los seis estados contados para pintar el resumen sin recorrer los
/// ítems (<c>invoiced</c>, <c>skipped</c> y <c>failed</c> se quedan porque la pantalla publicada los lee). Todo sale del estado
/// <b>efectivo</b> de cada pedido (spec 2026-11-24 §2): uno que quedó por confirmar sigue a su factura, así que una tanda <c>Finished</c>
/// puede mostrar uno <c>Sending</c> porque otra lo está reenviando. Es <c>Finished</c> cuando la tanda quedó cerrada o cuando ningún pedido
/// guardado le queda por procesar, y <c>finishedAt</c> siempre viene en una <c>Finished</c>: en una que quedó sin cerrar es la hora del
/// último pedido resuelto (<see cref="InvoiceBatch.ReadFinishedAt"/>). Nunca lleva la petición al proveedor, la clave ni sus
/// mensajes.</summary>
public sealed record InvoiceBatchDto(
    Guid Id,
    string Status,
    int Total,
    int Invoiced,
    int Skipped,
    int Failed,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<InvoiceBatchItemDto> Items,
    IReadOnlyList<InvoiceBatchStatusCountDto> StatusCounts)
{
    /// <param name="invoices">Las filas de factura enlazadas a los ítems, por id.</param>
    /// <param name="labels">Número y cliente de los pedidos de la tanda, por id de pedido.</param>
    /// <param name="queuedOrderIds">Los pedidos de la tanda que están en un ítem sin terminar, de ésta o de otra.</param>
    /// <param name="freights">La de flete de cada factura del pedido que existe en el proveedor, por el id de ésta.</param>
    /// <param name="unmarkedOrderIds">Los que al leer tienen la factura en el proveedor y el pedido sin la marca.</param>
    public static InvoiceBatchDto From(
        InvoiceBatch batch,
        IReadOnlyDictionary<Guid, Invoice> invoices,
        IReadOnlyDictionary<Guid, InvoicingOrderLabel> labels,
        IReadOnlyCollection<Guid> queuedOrderIds,
        DateTimeOffset now,
        InvoiceDtoReader reader,
        IReadOnlyDictionary<Guid, Invoice>? freights = null,
        IReadOnlyCollection<Guid>? unmarkedOrderIds = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var items = batch.Items
            .OrderBy(item => item.Position)
            .Select(item =>
            {
                var invoice = InvoiceBatchViews.Linked(item, invoices);
                return (Item: item, Invoice: invoice,
                    State: item.Effective(invoice, now, InvoiceBatchViews.Linked(item, freights)));
            })
            .ToList();
        var states = items.Select(row => row.State).ToList();
        var queued = queuedOrderIds.ToHashSet();
        var finishedAt = batch.ReadFinishedAt();
        return new(
            batch.Id,
            InvoiceBatchViews.StatusOf(finishedAt),
            items.Count,
            states.Count(state => state.Status == InvoiceBatchItemStatus.Invoiced),
            states.Count(state => state.Status == InvoiceBatchItemStatus.Skipped),
            states.Count(state => state.Status == InvoiceBatchItemStatus.Failed),
            batch.CreatedAt,
            finishedAt,
            [
                .. items.Select(row => InvoiceBatchItemDto.From(
                    row.Item,
                    row.State,
                    row.Invoice,
                    labels.GetValueOrDefault(row.Item.OrderId),
                    queued.Contains(row.Item.OrderId),
                    reader,
                    unmarkedOrderIds?.Contains(row.Item.OrderId) ?? false)),
            ],
            InvoiceBatchStatusCountDto.From(states));
    }
}

/// <summary>
/// Un pedido de una tanda como la pantalla lo dibuja (spec 2026-11-24 §5). <paramref name="Status"/> y <paramref name="ErrorCode"/> son
/// los efectivos. <paramref name="OrderNumber"/> y <paramref name="CustomerName"/> son los de <c>/orders</c>, leídos al momento (<c>null</c>
/// si el pedido no es del tenant): la pantalla de tandas no tiene las filas del listado. <paramref name="Provider"/> es el de la factura
/// enlazada (<c>null</c> si el ítem no tiene fila): la pantalla dice con qué proveedor salió cada pedido y no lo puede deducir de la empresa de
/// hoy. <paramref name="ErrorCode"/> viaja con el código vigente, también el de un ítem guardado con uno anterior
/// (<see cref="InvoicingStoredCodes"/>). <paramref name="ProviderErrors"/> son los códigos que
/// contestó el proveedor, en lista para que la pantalla no parta texto, y nunca sus mensajes; van vacíos en uno por confirmar cuyo
/// <paramref name="ErrorCode"/> no es el de su fila (el motivo de un reenvío que no salió), para no mezclar dos intentos.
/// <paramref name="Missing"/> trae, para un pedido
/// saltado por <c>invoicing.invoice.not_ready</c>, los códigos de lo que le faltaba (la pantalla los traduce igual que los del <c>preview</c>).
/// <paramref name="OrderMarkFailed"/> avisa que la factura existe pero el pedido no se pudo marcar; en uno que quedó por confirmar se
/// calcula al leer el detalle y en uno cuya factura se anuló en el proveedor va en <c>false</c>. <paramref name="CanResend"/>,
/// <paramref name="CanResolve"/> y <paramref name="MissingAvailableAt"/> (desde cuándo se acepta «No existe», si todavía hay que esperar)
/// van calculados porque la pantalla no ve desde cuándo se está mandando ni el reloj de 24 horas. <paramref name="CanResend"/> va en
/// <c>false</c> mientras una tanda sin terminar tenga el pedido (otra respondería 409), aunque este ítem siga por confirmar.
/// <paramref name="CanResolveMissing"/> es <paramref name="CanResolve"/> con la misma salvedad: «No existe» respondería 409, «Existe» no.
/// </summary>
public sealed record InvoiceBatchItemDto(
    Guid OrderId,
    int Position,
    string? OrderNumber,
    string? CustomerName,
    string Status,
    string? ErrorCode,
    IReadOnlyList<string> ProviderErrors,
    Guid? InvoiceId,
    string? InvoiceNumber,
    IReadOnlyList<string> Missing,
    bool OrderMarkFailed,
    bool CanResend,
    bool CanResolve,
    DateTimeOffset? MissingAvailableAt,
    InvoicingProviderRefDto? Provider,
    bool CanResolveMissing = false)
{
    /// <param name="queued">Un ítem sin terminar tiene el pedido.</param>
    /// <param name="unmarked">La lectura vio la factura en el proveedor y el pedido sin la marca.</param>
    public static InvoiceBatchItemDto From(
        InvoiceBatchItem item,
        InvoiceBatchItemState state,
        Invoice? invoice,
        InvoicingOrderLabel? label,
        bool queued,
        InvoiceDtoReader reader,
        bool unmarked = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reader);
        // El detalle de la fila explica el código de la fila: si por confirmar se muestra otro (el del ítem), o uno de la de flete,
        // es de otro intento.
        var explainsAnotherCode = state.ErrorCode != invoice?.ErrorCode
            && (state.Status == InvoiceBatchItemStatus.ToConfirm
                || InvoicingErrorCodes.SameReason(state.ErrorCode, InvoicingErrorCodes.InvoiceFreightPending)
                || InvoicingErrorCodes.SameReason(state.ErrorCode, InvoicingErrorCodes.InvoiceFreightNotCreated));
        return new(
            item.OrderId,
            item.Position,
            label?.OrderNumber,
            label?.CustomerName,
            state.Status.ToString(),
            reader.Neutral(state.ErrorCode),
            CodesOf(explainsAnotherCode ? null : invoice?.ErrorDetail),
            item.InvoiceId,
            state.InvoiceNumber,
            item.MissingCodes,
            // El aviso guardado era de una factura que ya se anuló: no queda número que marcar.
            invoice?.Status != InvoiceStatus.Annulled && (item.OrderMarkFailed || unmarked),
            !queued && state.CanResend,
            state.CanResolve,
            state.MissingAvailableAt,
            invoice is null ? null : reader.ProviderRefOf(invoice.ProviderKey),
            !queued && state.CanResolve);
    }

    // error_detail va como «codigo; invalid_total_payments: total»: de cada parte sólo el código. Lo que traiga espacios no lo es.
    private static string[] CodesOf(string? errorDetail) =>
        errorDetail is null
            ? []
            : [.. errorDetail.Split("; ")
                .Select(part => part.Split(':')[0].Trim())
                .Where(code => code.Length > 0 && !code.Any(char.IsWhiteSpace))];
}

/// <summary>Una tanda en la lista (spec 2026-11-24 §5). BFF: <paramref name="StatusCounts"/> trae los seis estados efectivos, incluso en
/// cero, así la pantalla pinta el avance de cada fila sin pedir el detalle. <paramref name="Status"/> y <paramref name="FinishedAt"/> salen
/// igual que en el detalle. <paramref name="Providers"/> (BFF): la pantalla del historial dice con qué proveedores salió cada tanda sin
/// pedir el detalle de cada una; sale de la factura de cada pedido, no de la empresa de hoy, así que no cambia si la empresa cambia de
/// proveedor. Sin repetir, en el orden de los pedidos, y viaja vacía, nunca nula.</summary>
public sealed record InvoiceBatchSummaryDto(
    Guid Id,
    string Status,
    int Total,
    IReadOnlyList<InvoiceBatchStatusCountDto> StatusCounts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<InvoicingProviderRefDto> Providers)
{
    public static InvoiceBatchSummaryDto From(
        InvoiceBatch batch,
        IReadOnlyDictionary<Guid, Invoice> invoices,
        DateTimeOffset now,
        InvoiceDtoReader reader,
        IReadOnlyDictionary<Guid, Invoice>? freights = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(reader);
        var states = batch.Items
            .Select(item => item.Effective(
                InvoiceBatchViews.Linked(item, invoices), now, InvoiceBatchViews.Linked(item, freights)))
            .ToList();
        var finishedAt = batch.ReadFinishedAt();
        return new(
            batch.Id,
            InvoiceBatchViews.StatusOf(finishedAt),
            batch.Items.Count,
            InvoiceBatchStatusCountDto.From(states),
            batch.CreatedAt,
            finishedAt,
            [
                .. batch.Items
                    .OrderBy(item => item.Position)
                    .Select(item => InvoiceBatchViews.Linked(item, invoices)?.ProviderKey)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .Select(reader.ProviderRefOf),
            ]);
    }
}

/// <summary>Las tandas del tenant, de la más nueva a la más vieja. <paramref name="Total"/> las cuenta todas, para el paginador.</summary>
public sealed record InvoiceBatchPageDto(
    IReadOnlyList<InvoiceBatchSummaryDto> Items, int Total, int Page, int PageSize);

/// <summary>Lo que comparten las lecturas de las tandas.</summary>
internal static class InvoiceBatchViews
{
    /// <param name="finishedAt">El de <see cref="InvoiceBatch.ReadFinishedAt"/>.</param>
    public static string StatusOf(DateTimeOffset? finishedAt) => finishedAt is null ? "InProgress" : "Finished";

    /// <summary>Lo que el diccionario tiene para la factura enlazada al ítem, o <c>null</c>.</summary>
    public static Invoice? Linked(InvoiceBatchItem item, IReadOnlyDictionary<Guid, Invoice>? invoices) =>
        item.InvoiceId is { } id ? invoices?.GetValueOrDefault(id) : null;

    /// <summary>Las filas de factura enlazadas a esos ítems, por id, en una sola consulta.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Invoice>> LinkedInvoicesAsync(
        IInvoiceRepository invoices,
        Guid tenantId,
        IEnumerable<InvoiceBatchItem> items,
        CancellationToken cancellationToken)
    {
        Guid[] ids = [.. items.Select(item => item.InvoiceId).OfType<Guid>().Distinct()];
        return (await invoices.ListByIdsAsync(tenantId, ids, cancellationToken)).ToDictionary(invoice => invoice.Id);
    }

    /// <summary>La fila enlazada de un pedido facturado o por confirmar cuya factura existe en el proveedor, o <c>null</c>. Sólo en ésos la
    /// lectura mira la de flete.</summary>
    public static Invoice? InvoiceAtProviderOf(
        InvoiceBatchItem item, IReadOnlyDictionary<Guid, Invoice> invoices) =>
        item.Status is InvoiceBatchItemStatus.Invoiced or InvoiceBatchItemStatus.ToConfirm
        && Linked(item, invoices) is
        {
            Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected,
        } invoice
            ? invoice
            : null;

    /// <summary>La de flete de cada una de esas facturas, por el id de la del pedido, en una sola consulta: la más nueva creada con ella o
    /// después. Una anterior es de un intento del pedido que ya no vale.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Invoice>> FreightsAsync(
        IInvoiceRepository invoices,
        Guid tenantId,
        IEnumerable<InvoiceBatchItem> items,
        IReadOnlyDictionary<Guid, Invoice> linked,
        CancellationToken cancellationToken)
    {
        Invoice[] orderInvoices =
            [.. items.Select(item => InvoiceAtProviderOf(item, linked)).OfType<Invoice>().DistinctBy(invoice => invoice.Id)];
        Guid[] orderIds = [.. orderInvoices.Select(invoice => invoice.OrderId).Distinct()];
        var byOrder = (await invoices.ListFreightAsync(tenantId, orderIds, cancellationToken)).ToLookup(freight => freight.OrderId);
        var freights = new Dictionary<Guid, Invoice>();
        foreach (var invoice in orderInvoices)
        {
            if (byOrder[invoice.OrderId]
                    .Where(freight => freight.CreatedAt >= invoice.CreatedAt)
                    .MaxBy(freight => freight.CreatedAt) is { } freight)
            {
                freights[invoice.Id] = freight;
            }
        }

        return freights;
    }
}

/// <summary>Crear una tanda (<c>invoicing.invoice.issue</c>). <paramref name="Payments"/> es opcional y sólo vale en una
/// tanda de un pedido: las formas de pago son por comprobante de ese pedido.</summary>
public sealed record CreateInvoiceBatchCommand(
    Guid TenantId, IReadOnlyList<Guid>? OrderIds, IReadOnlyList<InvoicePaymentInput>? Payments = null) : ICommand<InvoiceBatchDto>;

/// <summary>409 <c>invoicing.batch.order_in_progress</c>: esos pedidos ya están en una tanda sin terminar; <c>details.orderIds</c>
/// le dice a la pantalla cuáles.</summary>
public sealed class InvoiceBatchOrderInProgressException(IReadOnlyList<Guid> orderIds)
    : ResourceConflictException(InvoicingErrorCodes.InvoiceBatchOrderInProgress, "An order is already in an unfinished invoice batch."),
      IHasProblemExtensions
{
    public IReadOnlyList<Guid> OrderIds { get; } = orderIds;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { orderIds },
    };
}

/// <summary>La forma del cuerpo (422 <c>validation.failed</c> con el campo en camelCase): entre 1 y 50 pedidos, sin vacíos ni repetidos;
/// las formas de pago, con las reglas del comando de emisión y un solo pedido.</summary>
public sealed class CreateInvoiceBatchValidator : AbstractValidator<CreateInvoiceBatchCommand>
{
    public CreateInvoiceBatchValidator()
    {
        RuleFor(command => command.OrderIds)
            .NotNull()
            .Must(ids => ids is { Count: >= 1 and <= InvoiceBatch.MaxItems })
            .WithMessage($"A batch holds between 1 and {InvoiceBatch.MaxItems} orders.")
            .Must(ids => ids is null || (ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count))
            .WithMessage("The orders of a batch are required and cannot repeat.");
        RuleForEach(command => command.Payments).NotNull().ChildRules(InvoicePaymentInputRules.Configure);
        RuleFor(command => command.Payments)
            .Must((command, payments) => payments is not { Count: > 0 } || command.OrderIds is { Count: 1 })
            .WithMessage("Payment choices only travel with a batch of a single order.");
    }
}

/// <summary>
/// Crea la tanda y sus ítems <c>Pending</c> en una sola transacción. El <c>INSERT</c> de los ítems timbra al worker solo (<c>QueueDoorbellInterceptor</c>). No llama al proveedor ni mira los
/// pedidos: cada uno se revalida cuando le toca, con el handler de siempre, y una tanda con un pedido ajeno o inexistente lo ve saltado. Un
/// pedido que ya está en una tanda sin terminar es 409: la consulta lo dice antes de guardar y, si otra tanda lo toma entre medias, lo
/// frena el índice único. La auditoría lleva cuántos pedidos, si traía formas de pago y quién la pidió.
/// </summary>
public sealed class CreateInvoiceBatchHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoiceBatchRepository batches,
    IInvoicingOrders orders,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    IValidator<CreateInvoiceBatchCommand> validator,
    InvoiceDtoReader reader) : ICommandHandler<CreateInvoiceBatchCommand, InvoiceBatchDto>
{
    public async Task<InvoiceBatchDto> HandleAsync(CreateInvoiceBatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var inProgress = await batches.ListOpenOrderIdsAsync(command.TenantId, command.OrderIds!, cancellationToken);
        if (inProgress.Count > 0)
        {
            throw new InvoiceBatchOrderInProgressException(inProgress);
        }

        var now = clock.UtcNow;
        var paymentsJson = InvoiceBatchPayments.Serialize(command.Payments);
        var batch = InvoiceBatch.Create(
            Guid.CreateVersion7(), command.TenantId, executionContext.SubjectId, command.OrderIds!, now, paymentsJson);
        batches.Add(batch);
        auditPublisher.PublishDetails(
            command.TenantId,
            executionContext.SubjectId,
            InvoicingAuditActions.InvoiceBatchRequested,
            InvoicingAuditActions.InvoiceBatchResourceType,
            batch.Id.ToString(),
            JsonSerializer.Serialize(new { orders = batch.Items.Count, withPayments = paymentsJson is not null }),
            now);
        // Antes de guardar: si esta lectura falla, no queda una tanda creada detrás de un error.
        var labels = await orders.ListLabelsAsync(command.TenantId, command.OrderIds!, cancellationToken);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ResourceConflictException conflict) when (conflict.Code == InvoicingErrorCodes.InvoiceBatchOrderInProgress)
        {
            // Otra tanda tomó el pedido entre la consulta y el guardado: se vuelve a preguntar cuáles para dar el mismo 409.
            throw new InvoiceBatchOrderInProgressException(
                await batches.ListOpenOrderIdsAsync(command.TenantId, command.OrderIds!, cancellationToken));
        }

        // Recién creada, ningún pedido tiene factura enlazada y la tanda los tiene a todos.
        return InvoiceBatchDto.From(batch, new Dictionary<Guid, Invoice>(), labels, command.OrderIds!, now, reader);
    }
}

/// <summary>El detalle de una tanda (<c>invoicing.invoice.issue</c>).</summary>
public sealed record GetInvoiceBatchQuery(Guid TenantId, Guid BatchId) : IQuery<InvoiceBatchDto>;

/// <summary>El avance de una tanda. De otro tenant es 404 como si no existiera (la doble capa ya dio 403 si el tenant de la ruta no es el del
/// llamador).</summary>
public sealed class GetInvoiceBatchHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoiceBatchRepository batches,
    IInvoiceRepository invoices,
    IInvoicingOrders orders,
    IClock clock,
    InvoiceDtoReader reader,
    ILogger<GetInvoiceBatchHandler> logger)
    : IQueryHandler<GetInvoiceBatchQuery, InvoiceBatchDto>
{
    public async Task<InvoiceBatchDto> HandleAsync(GetInvoiceBatchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);
        var batch = await batches.FindAsync(query.TenantId, query.BatchId, cancellationToken)
            ?? throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceBatchNotFound, "The invoice batch was not found.");
        var linked = await InvoiceBatchViews.LinkedInvoicesAsync(invoices, query.TenantId, batch.Items, cancellationToken);
        Guid[] orderIds = [.. batch.Items.Select(item => item.OrderId)];
        var labels = await orders.ListLabelsAsync(query.TenantId, orderIds, cancellationToken);
        // Una sola pregunta por todos los pedidos, después de leer las facturas.
        var queued = await batches.ListOpenOrderIdsAsync(query.TenantId, orderIds, cancellationToken);
        var freights = await InvoiceBatchViews.FreightsAsync(invoices, query.TenantId, batch.Items, linked, cancellationToken);
        // Un ítem que quedó por confirmar no guarda si el pedido se marcó: cuando su factura ya existe, se pregunta al leer.
        var unmarked = new HashSet<Guid>();
        foreach (var item in batch.Items)
        {
            if (item.Status == InvoiceBatchItemStatus.ToConfirm
                && InvoiceBatchViews.InvoiceAtProviderOf(item, linked) is { } invoice
                && await InvoiceOrderMark.IsMissingAsync(orders, invoice, queued.Contains(item.OrderId), logger, cancellationToken))
            {
                unmarked.Add(item.OrderId);
            }
        }

        return InvoiceBatchDto.From(batch, linked, labels, queued, clock.UtcNow, reader, freights, unmarked);
    }
}

/// <summary>La lista de tandas (<c>invoicing.invoice.issue</c>). Los dos llegan como texto: un valor ilegible
/// es 422 <c>validation.failed</c> con su campo, como en los demás listados.</summary>
public sealed record ListInvoiceBatchesQuery(Guid TenantId, string? Page, string? PageSize) : IQuery<InvoiceBatchPageDto>;

public sealed class ListInvoiceBatchesValidator : AbstractValidator<ListInvoiceBatchesQuery>
{
    public ListInvoiceBatchesValidator()
    {
        RuleFor(query => query.Page)
            .Must(value => InvoiceBatchPaging.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.Page))
            .WithMessage("The page must be a whole number.");
        RuleFor(query => query.PageSize)
            .Must(value => InvoiceBatchPaging.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.PageSize))
            .WithMessage("The page size must be a whole number.");
    }
}

/// <summary>
/// Spec 2026-11-24 §5: todas las tandas del tenant, no sólo las propias, como el <c>GET</c> por id. En orden: tenant, permiso y módulo
/// (403, nunca 404); la forma (422). Los contadores salen del estado efectivo y los <c>providers</c> de las facturas enlazadas, así que se
/// leen en una sola consulta las filas de todos los pedidos de la página que tienen factura.
/// </summary>
public sealed class ListInvoiceBatchesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoiceBatchRepository batches,
    IInvoiceRepository invoices,
    IClock clock,
    IValidator<ListInvoiceBatchesQuery> validator,
    InvoiceDtoReader reader) : IQueryHandler<ListInvoiceBatchesQuery, InvoiceBatchPageDto>
{
    public async Task<InvoiceBatchPageDto> HandleAsync(ListInvoiceBatchesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var page = InvoiceBatchPaging.NormalizePage(Int(query.Page) ?? 1);
        var pageSize = InvoiceBatchPaging.NormalizePageSize(Int(query.PageSize) ?? 0);
        var (items, total) = await batches.SearchAsync(query.TenantId, page, pageSize, cancellationToken);
        // La fila de un pedido fallido no mueve los contadores, pero sí dice con qué proveedor se intentó.
        InvoiceBatchItem[] listed = [.. items.SelectMany(batch => batch.Items)];
        var linked = await InvoiceBatchViews.LinkedInvoicesAsync(invoices, query.TenantId, listed, cancellationToken);
        var freights = await InvoiceBatchViews.FreightsAsync(invoices, query.TenantId, listed, linked, cancellationToken);
        var now = clock.UtcNow;
        return new InvoiceBatchPageDto(
            [.. items.Select(batch => InvoiceBatchSummaryDto.From(batch, linked, now, reader, freights))], total, page, pageSize);
    }

    private static int? Int(string? value) => InvoiceBatchPaging.TryInt(value, out var parsed) ? parsed : null;
}

/// <summary>El paginado de la lista de tandas. Los dos valores llegan como texto. La lista de llamadas fallidas tiene todavía su propia
/// copia en el módulo de su Proveedor de facturación: el repo tiene una clase de paginado por módulo y los módulos no se ven. Juntarlas pediría una pieza
/// nueva compartida para una copia que se va cuando las llamadas fallidas lleguen aquí y se retire la ruta vieja.</summary>
internal static class InvoiceBatchPaging
{
    public const int DefaultPageSize = 25;

    public const int MaxPageSize = 100;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se recorta a ésta: sin el tope el producto se desborda y la consulta sale con un desplazamiento negativo (500).</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;

    public static int NormalizePage(int page) => Math.Clamp(page, 1, MaxPage);

    public static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => DefaultPageSize,
        > MaxPageSize => MaxPageSize,
        _ => pageSize,
    };

    public static bool TryInt(string? value, out int result) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}

/// <summary>Las formas de pago elegidas, tal como el ítem de la tanda las guarda (<c>payments_json</c>) hasta que el worker factura el
/// pedido. Una lista vacía es no haber elegido: se guarda <c>null</c> y se usa la propuesta de la cuenta de cobro.</summary>
public static class InvoiceBatchPayments
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string? Serialize(IReadOnlyList<InvoicePaymentInput>? payments) =>
        payments is { Count: > 0 } ? JsonSerializer.Serialize(payments, Options) : null;

    public static IReadOnlyList<InvoicePaymentInput>? Deserialize(string? json) =>
        !string.IsNullOrWhiteSpace(json) && JsonSerializer.Deserialize<List<InvoicePaymentInput>>(json, Options) is { Count: > 0 } payments
            ? payments
            : null;
}
