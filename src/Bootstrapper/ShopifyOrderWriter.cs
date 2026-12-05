using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Shopify.Application;
using Modules.Shopify.Domain;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-10-15 §6.2.3 y §6.3: Shopify → Quotations por <see cref="IExternalOrderWriter"/>, el único camino para crear un pedido
/// sin sesión HTTP (H4). Traduce los tipos propios de Shopify y los rechazos del pedido a resultados que el importador guarda en
/// el espejo.
/// <para><b>Cada llamada resuelve el escritor en un scope propio</b>: ante la carrera de la clave externa,
/// <c>ExternalOrderService</c> llama a <c>IQuotationsUnitOfWork.DiscardPendingChanges()</c>, que limpia todo el tracker de
/// <c>QuotationsDbContext</c>. En el scope del llamador ese tracker puede tener lo que haya leído o dejado pendiente otro
/// adaptador; en uno nuevo no hay nada que perder.</para>
/// </summary>
internal sealed class ShopifyOrderWriter(IServiceScopeFactory scopes) : IShopifyOrderWriter
{
    private const string AlreadyInvoiced = "order.order.already_invoiced";
    private const string AlreadyCancelled = "order.order.already_cancelled";

    // Lo lanza QuotationsUnitOfWork cuando otra alta tomó el mismo consecutivo a la vez: transitorio, se reintenta.
    private const string NumberTaken = "order.order.number_taken";

    // §6.3: un reembolso o una anulación del pago en Shopify no cambian el pedido de QEP.
    private static readonly HashSet<string> NotSynced = new(StringComparer.Ordinal) { "refunded", "partially_refunded", "voided" };

    public async Task<ShopifyOrderWriteResult> CreateAsync(ShopifyOrderDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var external = ToExternal(draft);
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        try
        {
            var result = await writer.CreateAsync(external, cancellationToken);
            return ShopifyOrderWriteResult.Written(
                result.OrderId, result.OrderNumber, result.Total, result.AlreadyExisted, result.ClientId, Fingerprint(result.Shipping));
        }
        catch (QuotationsDomainException error) when (error.Code != NumberTaken)
        {
            return ShopifyOrderWriteResult.Rejected(error.Code);
        }
        catch (ResourceNotFoundException error)
        {
            // La empresa de la cuenta de cobro ya no existe (quotation.billing.company_not_found): es una regla del pedido, no un
            // fallo transitorio, y reintentar no lo arregla.
            return ShopifyOrderWriteResult.Rejected(error.Code);
        }
    }

    public async Task<ShopifyOrderOutcome> SyncPaymentStatusAsync(
        Guid tenantId, Guid orderId, string financialStatus, CancellationToken cancellationToken)
    {
        var normalized = Normalize(financialStatus);
        if (NotSynced.Contains(normalized))
        {
            return ShopifyOrderOutcome.Unchanged;
        }

        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        try
        {
            await writer.SyncPaymentStatusAsync(tenantId, orderId, ToPaymentStatus(normalized), cancellationToken);
            return ShopifyOrderOutcome.Applied;
        }
        catch (QuotationsDomainException error)
        {
            // order.order.not_editable y order.order.payment_has_proofs (H5): con el pedido anulado o facturado, o con comprobantes
            // propios, el pago lo lleva QEP. Va a last_error del espejo y no se reintenta. Uno preparado o archivado sí lo recibe
            // (spec 2026-11-10 §3.2).
            return ShopifyOrderOutcome.Ignored(error.Code);
        }
        catch (ResourceNotFoundException error)
        {
            return ShopifyOrderOutcome.Ignored(error.Code);
        }
    }

    public async Task<ShopifyOrderOutcome> CancelAsync(
        Guid tenantId, Guid orderId, Guid byMembershipId, string reason, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        try
        {
            await writer.CancelAsync(tenantId, orderId, byMembershipId, reason, cancellationToken);
            return ShopifyOrderOutcome.Applied;
        }
        catch (QuotationsDomainException error) when (error.Code == AlreadyInvoiced)
        {
            return ShopifyOrderOutcome.AlreadyInvoiced;
        }
        catch (QuotationsDomainException error) when (error.Code == AlreadyCancelled)
        {
            return ShopifyOrderOutcome.AlreadyCancelled;
        }
        catch (QuotationsDomainException error)
        {
            return ShopifyOrderOutcome.Ignored(error.Code);
        }
        catch (ResourceNotFoundException error)
        {
            return ShopifyOrderOutcome.Ignored(error.Code);
        }
    }

    public async Task<ShopifyOrderWriteResult?> FindByExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var result = await writer.FindByExternalKeyAsync(tenantId, OrderSource.Shopify, externalKey, cancellationToken);
        return result is null
            ? null
            : ShopifyOrderWriteResult.Written(result.OrderId, result.OrderNumber, result.Total, alreadyExisted: true, result.ClientId);
    }

    /// <summary>Spec 2026-12-05 §6 (customers/redact): sólo pedidos de origen Shopify. Los errores se propagan: la entrega vuelve
    /// con su lease y el reintento es idempotente.</summary>
    public async Task<int> RedactBrowserIpAsync(
        Guid tenantId, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        return await writer.RedactBrowserIpAsync(tenantId, OrderSource.Shopify, externalKeys, cancellationToken);
    }

    public async Task<ShopifyOrderState?> ReadStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        var state = await writer.FindEditStateAsync(tenantId, orderId, cancellationToken);
        return state is null ? null : ToShopify(state);
    }

    /// <summary>Spec 2026-11-14 §4: las reglas del pedido vuelven como código; <c>concurrency.conflict</c> se propaga para que el
    /// llamador deje el cambio pendiente.</summary>
    public async Task<ShopifyOrderEditOutcome> ApplyEditAsync(ShopifyOrderEditDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var edit = new ExternalOrderEditDraft(
            draft.TenantId,
            draft.OrderId,
            draft.ExpectedVersion,
            OrderSource.Shopify,
            draft.Lines?
                .Select(line => new ExternalOrderLine(
                    line.VariantId, line.ProductId, line.Quantity, line.UnitPrice, line.DiscountPercentage, line.TaxPercentage))
                .ToArray(),
            draft.Shipping is not { } shipping
                ? null
                : shipping.IsStorePickup
                    ? ShippingDetails.None
                    : new ShippingDetails(
                        shipping.CarrierId, shipping.CarrierName, ToChargeMode(shipping.ChargeMode), shipping.FreightAmount,
                        shipping.FreightTaxPercentage),
            draft.ShippingParty is not { } party ? null : ToExternalParty(party),
            draft.ReplaceBuyerNotes,
            draft.BuyerNotes,
            ShopifyOrderImporter.RawAddressLabel,
            draft.OccurredAt,
            // Spec 2026-12-05: el medio de pago va aparte del envío; Shopify lo sigue mandando dentro de su borrador.
            draft.Shipping is { } paid ? PaymentModeOf(paid) : null);
        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IExternalOrderWriter>();
        try
        {
            return new ShopifyOrderEditOutcome(ToShopify(await writer.ApplyEditAsync(edit, cancellationToken)), null);
        }
        catch (QuotationsDomainException error)
        {
            return new ShopifyOrderEditOutcome(null, error.Code);
        }
        catch (ResourceNotFoundException error)
        {
            return new ShopifyOrderEditOutcome(null, error.Code);
        }
    }

    internal static ShopifyOrderState ToShopify(ExternalOrderEditState state) =>
        new(
            state.OrderId,
            state.Version,
            state.Status.ToString(),
            state.IsEditable,
            state.IsPrepared,
            state.IsInvoiced,
            state.PaymentStatus.ToString(),
            state.ClientId,
            state.Currency,
            state.IsStorePickup,
            state.Lines
                .Select(line => new ShopifyOrderLineState(
                    line.VariantId, line.ProductId, line.Quantity, line.UnitPrice, line.DiscountPercentage, line.TaxPercentage))
                .ToArray(),
            new ShopifyShippingDraft(
                state.IsStorePickup,
                state.Shipping.CarrierId,
                state.Shipping.CarrierName,
                state.Shipping.ChargeMode?.ToString(),
                state.Shipping.FreightAmount,
                state.Shipping.FreightTaxPercentage,
                state.PaymentMode == PaymentMode.CashOnDelivery),
            Fingerprint(state.ShippingParty),
            state.ShippingCountry,
            state.BuyerNotes,
            state.ChargesVat);

    private static ExternalOrderDraft ToExternal(ShopifyOrderDraft draft)
    {
        var shipping = draft.Shipping;
        var isStorePickup = shipping?.IsStorePickup == true;
        var cashOnDelivery = !isStorePickup && shipping?.CashOnDelivery == true;
        var party = isStorePickup || draft.ShippingParty is not { } shippingParty
            ? null
            : new QuotationPartyRequest(
                shippingParty.Name, null, shippingParty.Phone, shippingParty.Email, shippingParty.Address,
                shippingParty.DepartmentId, shippingParty.CityId, Country: shippingParty.Country, CityName: shippingParty.CityName,
                RegionId: shippingParty.RegionId, PostalCode: shippingParty.PostalCode);

        return new ExternalOrderDraft(
            draft.TenantId,
            OrderSource.Shopify,
            draft.ExternalReference,
            draft.ClientId,
            draft.AdvisorMembershipId,
            draft.PaymentMethod,
            draft.Notes,
            // La facturación va siempre a los datos del cliente (§6.2.3 paso 2).
            new QuotationPartiesRequest(Billing: null, Shipping: party, IsStorePickup: isStorePickup),
            new QuotationBillingAccountRequest(
                draft.BillingAccount.CompanyId, draft.BillingAccount.BankName, draft.BillingAccount.AccountNumber,
                draft.BillingAccount.Currency),
            draft.Lines
                .Select(line => new ExternalOrderLine(
                    line.VariantId, line.ProductId, line.Quantity, line.UnitPrice, line.DiscountPercentage, line.TaxPercentage))
                .ToArray(),
            // H5: con contraentrega el dominio sólo admite PaymentPending; el importador sincroniza el pago después (D-S26).
            cashOnDelivery ? OrderPaymentStatus.PaymentPending : ToPaymentStatus(Normalize(draft.FinancialStatus)),
            draft.OccurredAt,
            // D-S28: con recogida, ningún envío (el dominio lo rechazaría con shipping_not_allowed_on_pickup).
            isStorePickup || shipping is null
                ? ShippingDetails.None
                : new ShippingDetails(
                    shipping.CarrierId, shipping.CarrierName, ToChargeMode(shipping.ChargeMode), shipping.FreightAmount,
                    shipping.FreightTaxPercentage),
            draft.ExternalKey,
            draft.ExternalShippingTitle,
            draft.BuyerNotes,
            // Spec 2026-12-05: el medio de pago aparte del envío, con la misma regla de recogida (D-S28).
            cashOnDelivery ? PaymentMode.CashOnDelivery : PaymentMode.Prepaid,
            // Spec 2026-12-05 §3.2: tal cual; Order.CreateExternal la guarda canónica o null.
            draft.BrowserIp);
    }

    // Con recogida no hay contraentrega, como no hay envío (D-S28).
    private static PaymentMode PaymentModeOf(ShopifyShippingDraft shipping) =>
        !shipping.IsStorePickup && shipping.CashOnDelivery ? PaymentMode.CashOnDelivery : PaymentMode.Prepaid;

    /// <summary>El borrador de la parte como lo recibe Quotations. Lo usan los tres adaptadores que la escriben: un campo que no
    /// pase por acá se pierde en la edición, la corrección del asesor o la de ciudad.</summary>
    internal static ExternalShippingParty ToExternalParty(ShopifyPartyDraft party) =>
        new(
            party.Name, party.Phone, party.Email, party.Address, party.DepartmentId, party.CityId, party.PostalCode, party.Country,
            party.CityName, party.RegionId);

    // Spec 2026-10-26 D-C4: la parte de envío como la guardó Quotations. Una guardada está completa (OrderParty.IsComplete): en
    // Colombia vienen siempre departamento y ciudad, y fuera, la ciudad escrita; si no, es un error de programación y no una huella
    // a medias.
    internal static ShopifyShippingFingerprint? Fingerprint(ExternalShippingParty? party)
    {
        if (party is null)
        {
            return null;
        }

        var colombian = party.Country is null
            || string.Equals(party.Country, QuotationPartyDetails.ColombiaCountryCode, StringComparison.OrdinalIgnoreCase);
        if (colombian && party.DepartmentId is null)
        {
            throw new InvalidOperationException("A persisted Colombian shipping party always has a department.");
        }

        if (colombian && party.CityId is null)
        {
            throw new InvalidOperationException("A persisted Colombian shipping party always has a city.");
        }

        if (!colombian && string.IsNullOrWhiteSpace(party.CityName))
        {
            throw new InvalidOperationException("A persisted shipping party outside Colombia always has a city name.");
        }

        return new ShopifyShippingFingerprint(
            party.Name, party.Phone, party.Email, party.Address, party.DepartmentId, party.CityId, party.PostalCode, party.Country,
            party.CityName, party.RegionId);
    }

    private static string Normalize(string? financialStatus) => financialStatus?.Trim().ToLowerInvariant() ?? string.Empty;

    // §6.2.3 paso 4: paid → pagado; partially_paid → abono; cualquier otro (pending, authorized, expired…) → pendiente.
    private static OrderPaymentStatus ToPaymentStatus(string financialStatus) => financialStatus switch
    {
        "paid" => OrderPaymentStatus.FullPaymentReceived,
        "partially_paid" => OrderPaymentStatus.PartialPaymentReceived,
        _ => OrderPaymentStatus.PaymentPending,
    };

    // Sólo Charged y Free por nombre (§6.2.2 paso 3): «al cobro» nunca sale de la tienda, y Enum.TryParse solo aceptaría
    // también "5" o "Charged,Free". Es un error de programación del importador, no un dato de la tienda.
    private static FreightChargeMode? ToChargeMode(string? chargeMode)
    {
        if (string.IsNullOrWhiteSpace(chargeMode))
        {
            return null;
        }

        var trimmed = chargeMode.Trim();
        if (string.Equals(trimmed, nameof(FreightChargeMode.Charged), StringComparison.OrdinalIgnoreCase))
        {
            return FreightChargeMode.Charged;
        }

        if (string.Equals(trimmed, nameof(FreightChargeMode.Free), StringComparison.OrdinalIgnoreCase))
        {
            return FreightChargeMode.Free;
        }

        throw new ArgumentOutOfRangeException(
            nameof(chargeMode), chargeMode, "A store order is either Charged or Free; OnDelivery never comes from the store.");
    }
}
