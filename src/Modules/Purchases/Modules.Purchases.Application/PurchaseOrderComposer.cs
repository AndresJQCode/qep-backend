using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Arma los DTOs del contrato. Proveedores, nombres de miembros y fotos de las líneas se resuelven en lote (una llamada por
/// puerto, nunca una por orden ni por línea), y <c>allowedActions</c> cruza el estado con el permiso de gestionar (D-4).
/// </summary>
public sealed class PurchaseOrderComposer(
    IExecutionContext executionContext,
    IPurchasesSupplierLookup suppliers,
    IPurchasesMemberDirectory members,
    IReceivingModeReader receivingMode,
    IPurchasesCatalogLookup catalog,
    IWholesaleCatalog wholesaleCatalog)
{
    /// <summary>Lo que se muestra cuando la membresía ya no existe o el proveedor no está en el directorio.</summary>
    public const string UnknownName = "Sin nombre";

    /// <summary>D-19: el autor de la confirmación y la anulación que llegan del mayorista (sin miembro del comprador).</summary>
    public const string WholesalerName = "El mayorista";

    public async Task<PurchaseOrderDetailDto> DetailAsync(PurchaseOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);

        var supplierMap = await suppliers.FindManyAsync(order.TenantId, [order.SupplierId], cancellationToken);
        var memberIds = order.History
            .Select(entry => entry.MemberId)
            .Append(order.CreatedByMemberId)
            .Distinct()
            .ToArray();
        var names = await members.FindNamesAsync(order.TenantId, memberIds, cancellationToken);

        // Un proveedor que no está es una referencia blanda rota (Suppliers no borra): se muestra sin nombre y como inactivo
        // antes que tumbar el detalle con un 500.
        var supplier = supplierMap.TryGetValue(order.SupplierId, out var found)
            ? new PurchaseOrderSupplierDto(found.Id, found.Name, found.IsActive, found.LinkedTenantId is not null)
            : new PurchaseOrderSupplierDto(order.SupplierId, UnknownName, false);
        var totals = order.Totals();
        // Spec T3a §12 I10: un tenant que recibe con el WMS no ofrece «receive» (el handler lo rechazaría con 422). Una sola lectura.
        var receivesWithWms = order.Status == PurchaseOrderStatus.Confirmed
            && await receivingMode.IsReceivingEnabledAsync(order.TenantId, cancellationToken);
        var images = await LineImagesAsync(order, cancellationToken);
        // Tarjeta 613: una sola lectura de las variantes propias de las líneas; de ahí salen el producto de cada línea y cuáles faltan.
        var ownProducts = await OwnVariantsAsync(catalog, order, cancellationToken);
        var unlinkedLineCount = order.UnlinkedLines(ownProducts.Keys.ToHashSet()).Count;
        var receiveBlocked = unlinkedLineCount > 0;

        return new PurchaseOrderDetailDto(
            order.Id.Value,
            order.Number,
            order.Status.ToString(),
            order.ConfirmedWithChanges,
            order.Version,
            supplier,
            order.Currency,
            order.Notes,
            new PurchaseOrderMemberDto(order.CreatedByMemberId, NameOf(names, order.CreatedByMemberId)),
            order.CreatedAt,
            order.Lines.Select(line => ToLine(line, images, ownProducts)).ToList(),
            totals is null ? null : ToDetailTotals(totals),
            order.RequestedTotals()?.Total,
            order.History
                .OrderBy(entry => entry.Sequence)
                .Select(entry => new PurchaseOrderHistoryDto(
                    entry.Status.ToString(),
                    entry.OccurredAt,
                    order.IsLinked && entry.MemberId == Guid.Empty ? WholesalerName : NameOf(names, entry.MemberId)))
                .ToList(),
            AllowedActions(order, receivesWithWms || receiveBlocked),
            ModeOf(order),
            order.LinkedOrderNumber is { } linkedOrderNumber ? new PurchaseOrderLinkedDto(linkedOrderNumber) : null,
            new PurchaseOrderChangesDto(
                order.Lines.Count(line => line.Status == PurchaseOrderLineStatus.Changed),
                order.Lines.Count(line => line.Status == PurchaseOrderLineStatus.Added),
                order.Lines.Count(line => line.Status == PurchaseOrderLineStatus.Rejected),
                order.Lines.Count(line => line.CreatedInCatalog)),
            new PurchaseOrderEmailDto(
                order.LastEmailStatus?.ToString(),
                order.LastEmailTo,
                order.LastEmailAt,
                supplierMap.TryGetValue(order.SupplierId, out var emailSupplier) ? emailSupplier.Email : null),
            order.HasPrices,
            // Spec 2026-12-18 R6: lo escrito a mano en una externa, para repintar el formulario. Nada si no se escribió nada.
            order.IsLinked || (order.FreightSubtotal == 0m && order.FreightTaxAmount == 0m)
                ? null
                : new PurchaseOrderFreightDto(order.FreightSubtotal, order.FreightTaxAmount),
            order.IsLinked || order.Withholdings.Count == 0
                ? null
                : [.. order.Withholdings.Select(withholding => new PurchaseOrderWithholdingDto(
                    withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount))],
            unlinkedLineCount,
            receiveBlocked ? nameof(PurchaseOrderReceiveBlockedReason.UnlinkedLines) : null);
    }

    public async Task<IReadOnlyList<PurchaseOrderSummaryDto>> SummariesAsync(
        Guid tenantId, IReadOnlyList<PurchaseOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
        {
            return [];
        }

        var supplierIds = orders.Select(order => order.SupplierId).Distinct().ToArray();
        var supplierMap = await suppliers.FindManyAsync(tenantId, supplierIds, cancellationToken);

        return orders
            .Select(order => new PurchaseOrderSummaryDto(
                order.Id.Value,
                order.Number,
                order.Status.ToString(),
                order.ConfirmedWithChanges,
                new PurchaseOrderSupplierRefDto(
                    order.SupplierId,
                    supplierMap.TryGetValue(order.SupplierId, out var supplier) ? supplier.Name : UnknownName),
                order.Currency,
                order.Totals()?.Total,
                order.CreatedAt,
                order.Lines.Count,
                order.IsLinked,
                ModeOf(order),
                order.HasPrices))
            .ToList();
    }

    internal static PurchaseOrderTotalsDto ToTotals(PurchaseOrderTotals totals) =>
        new(totals.Subtotal, totals.Tax, totals.Total);

    // Spec 2026-12-17 rama 1 (R6/R7): la foto del mayorista sólo viaja si la aprobación trajo algo. Una orden externa o aprobada
    // antes del cambio no la tiene, y el detalle sale como hasta ahora (los campos opcionales, ausentes).
    // DECISIÓN: «no trae nada» = sin envío, sin retenciones, sin desglose y sin excedente; así no hay un segundo marcador.
    internal static PurchaseOrderTotalsDto ToDetailTotals(PurchaseOrderTotals totals) =>
        totals.FreightSubtotal == 0m && totals.FreightTax == 0m && totals.RetentionAmount == 0m
            && !totals.VatSurplus && totals.Withholdings.Count == 0
            ? ToTotals(totals)
            : new PurchaseOrderTotalsDto(
                totals.Subtotal,
                totals.Tax,
                totals.Total,
                totals.FreightSubtotal,
                totals.FreightTax,
                totals.VatSurplus,
                totals.RetentionAmount,
                totals.NetTotal,
                [.. totals.Withholdings.Select(withholding => new PurchaseOrderWithholdingDto(
                    withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount))]);

    /// <summary>Reenviar el correo no es una transición del dominio: se suma al final cuando la orden ya salió y no está cancelada.</summary>
    public const string ResendEmailAction = "resend_email";

    // «Recibir» no se ofrece cuando el WMS recibe (el handler respondería 422 receive_by_wms) ni con líneas por vincular (422
    // lines_unlinked). Se filtra acá y no en PurchaseOrder.AllowedActions: si saliera de ahí, recibir respondería 409 invalid_transition
    // y no el 422 del contrato.
    private List<string> AllowedActions(PurchaseOrder order, bool receiveClosed)
    {
        if (!executionContext.HasPermission(PurchasesPermissions.OrderManage))
        {
            return [];
        }

        var actions = order.AllowedActions()
            .Where(action => !(receiveClosed && action == PurchaseOrderAction.Receive))
            .Select(action => action.ToString().ToLowerInvariant())
            .ToList();
        if (order.CanEmailSupplier)
        {
            actions.Add(ResendEmailAction);
        }

        return actions;
    }

    /// <summary>
    /// La foto de cada línea, por id de línea. Una línea con variante propia sale del catálogo del tenant y no cae a la del
    /// mayorista aunque la suya falte; sin variante propia, de la variante del mayorista de esa orden. A lo sumo una llamada a
    /// cada catálogo, y ninguna al que no tenga líneas.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> LineImagesAsync(
        PurchaseOrder order, CancellationToken cancellationToken)
    {
        var ownIds = order.Lines
            .Where(line => line.VariantId is not null)
            .Select(line => line.VariantId!.Value)
            .Distinct()
            .ToArray();
        IReadOnlyDictionary<Guid, PurchasesLineImage> own = ownIds.Length == 0
            ? new Dictionary<Guid, PurchasesLineImage>()
            : await catalog.FindImagesAsync(order.TenantId, ownIds, cancellationToken);

        var wholesalerIds = order.Lines
            .Where(line => line.VariantId is null && line.SupplierVariantId is not null)
            .Select(line => line.SupplierVariantId!.Value)
            .Distinct()
            .ToArray();
        IReadOnlyDictionary<Guid, PurchasesLineImage> wholesaler =
            order.SupplierTenantId is { } supplierTenantId && wholesalerIds.Length > 0
                ? await wholesaleCatalog.FindVisibleImagesAsync(
                    order.TenantId, supplierTenantId, wholesalerIds, cancellationToken)
                : new Dictionary<Guid, PurchasesLineImage>();

        var images = new Dictionary<Guid, PurchasesLineImage>();
        foreach (var line in order.Lines)
        {
            var image = line.VariantId is { } variantId
                ? own.GetValueOrDefault(variantId)
                : line.SupplierVariantId is { } supplierVariantId ? wholesaler.GetValueOrDefault(supplierVariantId) : null;
            if (image is not null)
            {
                images[line.Id] = image;
            }
        }

        return images;
    }

    /// <summary>
    /// Las variantes propias vivas de las líneas, por id, en una sola llamada al catálogo (ninguna si ninguna línea tiene variante).
    /// Una variante que ya no existe no viene: esa línea está por vincular. Es la única lectura que alimenta
    /// <see cref="PurchaseOrder.UnlinkedLines"/>: el detalle, recibir y vincular la comparten.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> OwnVariantsAsync(
        IPurchasesCatalogLookup catalog, PurchaseOrder order, CancellationToken cancellationToken)
    {
        var ownIds = order.Lines
            .Where(line => line.VariantId is not null)
            .Select(line => line.VariantId!.Value)
            .Distinct()
            .ToArray();
        return ownIds.Length == 0
            ? new Dictionary<Guid, PurchasesVariantRef>()
            : await catalog.FindVariantsAsync(order.TenantId, ownIds, cancellationToken);
    }

    private static PurchaseOrderLineDto ToLine(
        PurchaseOrderLine line,
        IReadOnlyDictionary<Guid, PurchasesLineImage> images,
        IReadOnlyDictionary<Guid, PurchasesVariantRef> ownProducts) => new(
        line.Id,
        line.VariantId,
        line.Code,
        line.Name,
        line.Quantity,
        line.ConfirmedQuantity,
        line.UnitCost,
        line.ConfirmedUnitCost,
        line.TaxRatePercent,
        line.Status.ToString(),
        line.Subtotal,
        line.SupplierVariantId,
        line is { ListBasePrice: { } basePrice, ListDiscountPercent: { } discount, ListUnitPrice: { } unitPrice }
            ? new PurchaseOrderListPriceDto(basePrice, discount, unitPrice)
            : null,
        line.CreatedInCatalog,
        images.GetValueOrDefault(line.Id)?.ImageUrl,
        images.GetValueOrDefault(line.Id)?.ThumbnailUrl,
        line.Amounts is not null ? line.GrossUnitPrice : null,
        line.GrossUnitPrice is not null ? line.Amounts?.Total : null,
        line.VariantId is { } variantId && ownProducts.TryGetValue(variantId, out var own)
            ? new PurchaseOrderLineOwnProductDto(own.VariantId, own.Code, own.Name)
            : null,
        line.ChangeReason);

    private static string ModeOf(PurchaseOrder order) =>
        order.IsLinked ? PurchaseOrderModes.Linked : PurchaseOrderModes.External;

    private static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid memberId) =>
        names.TryGetValue(memberId, out var name) && !string.IsNullOrWhiteSpace(name) ? name : UnknownName;
}
