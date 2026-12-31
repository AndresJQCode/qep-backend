using BuildingBlocks.Domain;
using Microsoft.Extensions.Logging;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Mayorista fase 3: lo que hace en el comprador el evento del mayorista, ya leído del inbox. No abre transacción: la abre el
/// procesador (Task 7), que marca el evento procesado según el <see cref="WholesaleEventOutcome"/>.
/// <list type="bullet">
/// <item>D-20: un evento que no calza (orden de otro comprador, de otro mayorista o de otro pedido) se ignora y se registra.</item>
/// <item>Ruling X8b: si la orden sigue en borrador, el envío no terminó de guardarse (la ventana de D-8): se reintenta.</item>
/// <item>Ruling X2: crear productos nunca frena la confirmación. Una falla deja esas líneas sin variante, registrada, y la
/// confirmación se guarda igual.</item>
/// <item>Tarjeta 611: sólo el vínculo del producto del proveedor decide. Con vínculo, la línea usa su variante propia (o la crea,
/// si el vínculo está pendiente).</item>
/// <item>Tarjeta 613: <b>nunca se empareja por código</b>. Una línea sin vínculo, con un vínculo huérfano o que agregó el mayorista
/// queda por vincular aunque exista un producto propio con su código, y no se recibe hasta vincularla.</item>
/// </list>
/// </summary>
public sealed partial class WholesaleOrderEventApplier(
    IPurchaseOrderRepository orders,
    IPurchasesCatalogWriter catalogWriter,
    CreatedProductImageCopier imageCopier,
    ISupplierProductRepository supplierProducts,
    IPurchasesCatalogLookup catalog,
    OwnCodeSuggester codes,
    SupplierProductPreference preference,
    IPurchasesAuditPublisher auditPublisher,
    IPurchaseOrderEventPublisher events,
    IPurchasesUnitOfWork unitOfWork,
    ILogger<WholesaleOrderEventApplier> logger)
{
    // D-22: la traza queda en el comprador, firmada por nadie del tenant.
    private static readonly string[] WholesalerField = ["wholesaler"];

    // Spec 2026-11-21: las fotos de los productos que esta aprobación creó. El applier es del scope de un mensaje, así que la
    // lista es de ese mensaje; el procesador las copia sólo después de confirmar.
    private readonly List<PendingProductImage> _pendingImages = [];

    /// <summary>
    /// Copia la foto de cada producto que la última aprobación creó. Se llama **después** del commit: nunca lanza (el mensaje ya
    /// quedó procesado) y una falla no impide las demás.
    /// </summary>
    public async Task CopyPendingImagesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pending = _pendingImages.ToArray();
        _pendingImages.Clear();
        await imageCopier.CopyAsync(pending, now, cancellationToken);
    }

    public async Task<WholesaleEventOutcome> ApplyApprovedAsync(
        WholesaleApproval approval, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var (order, outcome) = await MatchAsync(
            approval.BuyerTenantId, approval.PurchaseOrderId, approval.WholesalerTenantId, approval.OrderId, cancellationToken);
        if (order is null)
        {
            return outcome;
        }

        // Revisión del bloque B, M2: costos en otra moneda nunca se aplican en silencio, y reintentar no lo arregla.
        if (approval.Currency is { } currency && !string.Equals(currency, order.Currency, StringComparison.OrdinalIgnoreCase))
        {
            LogCurrencyMismatch(logger, approval.BuyerTenantId, approval.PurchaseOrderId, currency, order.Currency);
            return WholesaleEventOutcome.Ignored;
        }

        // El costo de la orden es sin IVA (D-9); la tasa que viaja es la efectiva de la línea del pedido. El precio con IVA viaja
        // también: con él la línea confirmada calcula con la cuenta del pedido (spec 2026-12-17 R3).
        var finalLines = approval.Lines
            .Select(line => new WholesalerFinalLine(
                line.SourcePurchaseOrderLineId,
                line.VariantId,
                line.Code,
                line.Name,
                line.Quantity,
                PurchaseOrderMath.NetOfVat(line.UnitPrice, line.TaxPercentage),
                line.TaxPercentage,
                line.UnitPrice,
                line.ChangeReason))
            .ToList();
        // Spec 2026-12-17 rama 1 (R2): la foto de los totales viaja con la aprobación; nula en un evento publicado antes
        // del cambio, y la orden queda con envío y retenciones en 0 (R6).
        if (!order.ApplyWholesalerApproval(finalLines, now, approval.Totals, approval.RemovedReasons))
        {
            // D-21: repetido o fuera de orden (ya confirmada, recibida o cancelada): nada cambia.
            LogRepeated(logger, approval.BuyerTenantId, approval.PurchaseOrderId, order.Status);
            return WholesaleEventOutcome.Ignored;
        }

        await LinkCatalogAsync(order, now, cancellationToken);
        Audit(order, PurchasesAuditActions.Confirmed, now);
        // Tarjeta 943: sólo acá, después de saber que confirmó, y en el mismo SaveChanges que la orden.
        events.PublishWholesaleConfirmed(order, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return WholesaleEventOutcome.Applied;
    }

    public async Task<WholesaleEventOutcome> ApplyCancelledAsync(
        WholesaleCancellation cancellation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        var (order, outcome) = await MatchAsync(
            cancellation.BuyerTenantId, cancellation.PurchaseOrderId, cancellation.WholesalerTenantId, cancellation.OrderId,
            cancellationToken);
        if (order is null)
        {
            return outcome;
        }

        // Ya cancelada (la canceló el distribuidor, que es quien emitió este evento de vuelta) o recibida: nada cambia.
        if (!order.ApplyWholesalerCancellation(now))
        {
            LogRepeated(logger, cancellation.BuyerTenantId, cancellation.PurchaseOrderId, order.Status);
            return WholesaleEventOutcome.Ignored;
        }

        Audit(order, PurchasesAuditActions.Cancelled, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return WholesaleEventOutcome.Applied;
    }

    // La orden se busca en el tenant del comprador que dice el evento; después se comprueba que la emitió su mayorista y que
    // es su pedido. Sólo un borrador vinculado de ese mayorista y sin pedido todavía se reintenta.
    private async Task<(PurchaseOrder? Order, WholesaleEventOutcome Outcome)> MatchAsync(
        Guid buyerTenantId,
        Guid purchaseOrderId,
        Guid wholesalerTenantId,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var order = await orders.GetAsync(buyerTenantId, new PurchaseOrderId(purchaseOrderId), cancellationToken);
        if (order is null || order.SupplierTenantId != wholesalerTenantId)
        {
            LogMismatch(logger, buyerTenantId, purchaseOrderId, wholesalerTenantId, orderId);
            return (null, WholesaleEventOutcome.Ignored);
        }

        if (order is { Status: PurchaseOrderStatus.Draft, LinkedOrderId: null })
        {
            LogNotSentYet(logger, buyerTenantId, purchaseOrderId, orderId);
            return (null, WholesaleEventOutcome.RetryLater);
        }

        if (order.LinkedOrderId != orderId)
        {
            LogMismatch(logger, buyerTenantId, purchaseOrderId, wholesalerTenantId, orderId);
            return (null, WholesaleEventOutcome.Ignored);
        }

        return (order, WholesaleEventOutcome.Applied);
    }

    // Tarjeta 613: sólo el vínculo vigente decide. Las líneas con vínculo vigente usan su variante propia (o crean la que el vínculo
    // pendiente eligió); las demás —sin vínculo, con un vínculo huérfano o agregadas por el mayorista— quedan por vincular.
    private async Task LinkCatalogAsync(PurchaseOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var needing = order.LinesNeedingCatalog();
        if (needing.Count == 0)
        {
            return;
        }

        var live = await LoadLiveLinksAsync(order, needing, cancellationToken);
        var linkedLines = needing.Where(line => line.SupplierVariantId is { } id && live.ContainsKey(id)).ToList();
        await LinkByProductAsync(order, linkedLines, live, now, cancellationToken);
    }

    // Los vínculos vigentes de las líneas, con bloqueo: dos órdenes confirmadas a la vez no crean dos veces el mismo producto pendiente
    // (la segunda espera y ve la variante ya puesta). Un vínculo cuya variante propia ya no existe es huérfano: se lee como «sin vincular».
    private async Task<Dictionary<Guid, SupplierProduct>> LoadLiveLinksAsync(
        PurchaseOrder order, IReadOnlyList<PurchaseOrderLine> lines, CancellationToken cancellationToken)
    {
        var supplierVariantIds = lines.Where(line => line.SupplierVariantId is not null)
            .Select(line => line.SupplierVariantId!.Value)
            .Distinct()
            .ToArray();
        var links = supplierVariantIds.Length == 0
            ? []
            : await supplierProducts.FindManyForUpdateAsync(order.TenantId, order.SupplierId, supplierVariantIds, cancellationToken);

        var variantIds = links.Where(link => !link.IsPending).Select(link => link.VariantId!.Value).Distinct().ToArray();
        var existing = variantIds.Length == 0
            ? new Dictionary<Guid, PurchasesVariantRef>()
            : (await catalog.FindVariantsAsync(order.TenantId, variantIds, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);

        // Sólo los vínculos de mayorista traen variante del proveedor: FindManyForUpdateAsync filtra por ella.
        return links
            .Where(link => link.IsPending || existing.ContainsKey(link.VariantId!.Value))
            .ToDictionary(link => link.SupplierVariantId!.Value);
    }

    // Una variante propia por producto del proveedor. Un vínculo ya vinculado no mira el código; uno pendiente crea el producto con
    // el nombre y el código elegidos y queda completo. Si no se puede crear, las líneas quedan sin variante y el vínculo, pendiente.
    private async Task LinkByProductAsync(
        PurchaseOrder order,
        IReadOnlyList<PurchaseOrderLine> lines,
        Dictionary<Guid, SupplierProduct> live,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var group in lines.GroupBy(line => line.SupplierVariantId!.Value))
        {
            var link = live[group.Key];
            var first = group.First();
            if (!link.IsPending)
            {
                foreach (var line in group)
                {
                    order.LinkLineToCatalog(line.Id, link.VariantId!.Value, created: false);
                }

                continue;
            }

            var entry = await CreatePendingProductAsync(order, link, first, now, cancellationToken);
            if (entry is null)
            {
                continue;
            }

            link.LinkTo(entry.VariantId, now);
            // Tarjeta 615: al completar el pendiente, el primer vínculo de la variante nueva es el preferido. El procesador ya abrió la
            // transacción, así que el candado de la variante se toma acá. Tarjeta 690: aquí la fila va antes que la variante (al revés del
            // orden de los demás), y no puede abrazarse: esa variante la acaba de crear esta transacción, sin confirmar, así que nadie más
            // conoce su id ni puede tener su candado, y por lo tanto nunca espera con filas tomadas.
            await preference.MarkIfFirstAsync(link, now, cancellationToken);
            foreach (var line in group)
            {
                order.LinkLineToCatalog(line.Id, entry.VariantId, line.Id == first.Id);
            }

            if (order.SupplierTenantId is { } supplierTenant)
            {
                _pendingImages.Add(new PendingProductImage(order.TenantId, supplierTenant, group.Key, entry.ProductId));
            }
        }
    }

    // Crea el producto del vínculo pendiente. Si otro producto tomó el código elegido entre el vínculo y la confirmación, pide uno
    // libre al sugeridor y reintenta una sola vez (el producto queda editable en el catálogo). Cualquier otra falla, o la segunda,
    // es el ruling X2: se registra y la confirmación se guarda igual.
    private async Task<PurchasesCatalogEntry?> CreatePendingProductAsync(
        PurchaseOrder order, SupplierProduct link, PurchaseOrderLine first, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var chosen = link.NewProductCode!;
        var draft = new PurchasesCatalogDraft(
            order.TenantId, chosen, link.NewProductName!, order.Currency, first.ConfirmedUnitCost, now);
        try
        {
            return await catalogWriter.CreateVariantAsync(draft, cancellationToken);
        }
        catch (DomainException exception) when (exception.Code == PurchasesErrorCodes.OwnCodeTaken)
        {
            LogChosenCodeTaken(logger, order.TenantId, order.Id.Value, chosen);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCatalogFailed(logger, exception, order.TenantId, order.Id.Value, chosen);
            return null;
        }

        try
        {
            var free = await codes.SuggestAsync(order.TenantId, chosen, cancellationToken);
            var entry = await catalogWriter.CreateVariantAsync(draft with { Code = free }, cancellationToken);
            LogCreatedWithFreeCode(logger, order.TenantId, order.Id.Value, chosen, free);
            return entry;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCatalogFailed(logger, exception, order.TenantId, order.Id.Value, chosen);
            return null;
        }
    }

    private void Audit(PurchaseOrder order, string action, DateTimeOffset now) =>
        auditPublisher.Publish(
            order.TenantId,
            Guid.Empty,
            action,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            WholesalerField,
            now);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wholesale event for purchase order {PurchaseOrderId} of tenant {TenantId} does not match it (wholesaler {WholesalerTenantId}, order {OrderId}); ignored.")]
    private static partial void LogMismatch(
        ILogger logger, Guid tenantId, Guid purchaseOrderId, Guid wholesalerTenantId, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Wholesale approval for purchase order {PurchaseOrderId} of tenant {TenantId} is in {EventCurrency} but the order is in {OrderCurrency}; it is not applied.")]
    private static partial void LogCurrencyMismatch(
        ILogger logger, Guid tenantId, Guid purchaseOrderId, string eventCurrency, string orderCurrency);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wholesale event for purchase order {PurchaseOrderId} of tenant {TenantId} (order {OrderId}) found it still in draft; it will be retried.")]
    private static partial void LogNotSentYet(ILogger logger, Guid tenantId, Guid purchaseOrderId, Guid orderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wholesale event for purchase order {PurchaseOrderId} of tenant {TenantId} changed nothing: the order is {Status}.")]
    private static partial void LogRepeated(ILogger logger, Guid tenantId, Guid purchaseOrderId, PurchaseOrderStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The code {Code} chosen for a supplier product of purchase order {PurchaseOrderId} of tenant {TenantId} was taken by another product; a free one is requested.")]
    private static partial void LogChosenCodeTaken(ILogger logger, Guid tenantId, Guid purchaseOrderId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The product chosen as {ChosenCode} for purchase order {PurchaseOrderId} of tenant {TenantId} was created with the free code {FreeCode}; it can be edited in the catalog.")]
    private static partial void LogCreatedWithFreeCode(
        ILogger logger, Guid tenantId, Guid purchaseOrderId, string chosenCode, string freeCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not find or create the catalog product {Code} for purchase order {PurchaseOrderId} of tenant {TenantId}; its lines stay without a catalog product.")]
    private static partial void LogCatalogFailed(
        ILogger logger, Exception exception, Guid tenantId, Guid purchaseOrderId, string code);
}
