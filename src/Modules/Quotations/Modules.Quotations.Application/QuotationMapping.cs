using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

internal static class QuotationMapping
{
    public static QuotationDto ToDto(this Quotation quotation) => new(
        quotation.Id.Value,
        quotation.QuotationNumber,
        quotation.ClientId,
        quotation.AdvisorId.Value,
        quotation.Status.ToString(),
        quotation.CreatedAt,
        quotation.ValidUntil,
        quotation.PaymentMethod,
        quotation.Currency,
        quotation.Subtotal,
        quotation.TaxPercentage,
        quotation.TaxAmount,
        quotation.DiscountAmount,
        quotation.Total,
        // El efectivo y no el snapshot: ver el comentario de QuotationDto.CustomerVatSurplus.
        quotation.AppliesVatSurplus,
        quotation.RetentionAmount,
        quotation.NetTotal,
        quotation.Notes,
        quotation.Parties.Select(ToDto).ToArray(),
        quotation.BillingUsesBusinessName,
        // Derivado para el frontend viejo (spec impuestos por tipo §9.3): con parte propia, si hay algún selector
        // (= billingWithholdingTaxRates no vacía); nunca null con parte propia, porque el frontend viejo bloquea la
        // conversión con null.
        quotation.Billing is null ? null : quotation.BillingWithholdings.Any(),
        quotation.PartyVatSurplus,
        quotation.IsStorePickup,
        quotation.BillsToFinalConsumer,
        ToFinalConsumerDto(quotation.FinalConsumer),
        ToDto(quotation.BillingAccount),
        quotation.CreatedBy.Value,
        quotation.UpdatedBy?.Value,
        quotation.UpdatedAt,
        quotation.SentAt,
        quotation.PdfFileId,
        quotation.CanBeSent,
        quotation.HasChangesSinceSent,
        quotation.CanBeConvertedToOrder,
        quotation.Items.Select(item => ToDto(item, quotation.PriceRounding)).ToArray(),
        quotation.Version,
        quotation.ShippingDtoOf(),
        quotation.FreightSubtotal,
        quotation.FreightTaxAmount,
        [.. quotation.AppliedWithholdings.Select(ToDto)],
        [.. quotation.CustomerWithholdings.Select(ToRateDto)],
        [.. quotation.BillingWithholdings.Select(ToRateDto)],
        quotation.GlobalScaleFloor,
        quotation.IsRetail,
        quotation.OperationCityId,
        [.. quotation.WithholdingVerdicts.Select(ToDto)],
        quotation.RequiresShipping,
        quotation.Kind.ToString(),
        ProjectScopeDto.From(quotation.ProjectScope, quotation.Currency),
        quotation.PaymentMode.ToString(),
        ItemizesTax: quotation.ItemizesTax);

    /// <summary>El veredicto de una tasa tal como viaja (spec retenciones por UVT §6); el motivo, con el nombre del enum. La
    /// usa también el pedido.</summary>
    internal static WithholdingVerdictDto ToDto(WithholdingVerdict verdict) => new(
        verdict.Rate.TaxRateId,
        verdict.Rate.Name,
        verdict.Rate.Type,
        verdict.Rate.Country,
        verdict.Rate.Percentage,
        verdict.Rate.CatalogPercentage,
        verdict.Rate.Overridden,
        verdict.Rate.CityId,
        verdict.Applies,
        verdict.Reason.ToString(),
        verdict.Base,
        verdict.Rate.MinimumBase,
        verdict.Rate.MinimumBaseUnit,
        verdict.MinimumBaseAmount,
        verdict.Rate.TaxUnitValue,
        verdict.Rate.TaxUnitYear,
        verdict.Amount,
        verdict.Rate.AppliesTo.ToString());

    /// <summary>Una retención aplicada tal como viaja (spec impuestos por tipo §9.3). La usa también el pedido.</summary>
    internal static WithholdingDto ToDto(DocumentWithholding withholding) => new(
        withholding.TaxRateId,
        withholding.Name,
        withholding.Type,
        withholding.Country,
        withholding.Percentage,
        withholding.MinimumBase,
        withholding.MinimumBaseUnit,
        withholding.TaxUnitValue,
        withholding.BaseAmount,
        withholding.Amount,
        withholding.CatalogPercentage,
        withholding.Overridden,
        withholding.CityId,
        withholding.AppliesTo.ToString());

    /// <summary>Una tasa congelada, aplique o no: lo que prellena un selector.</summary>
    internal static WithholdingTaxRateDto ToRateDto(DocumentWithholding withholding) => new(
        withholding.TaxRateId,
        withholding.Name,
        withholding.Type,
        withholding.Country,
        withholding.Percentage,
        withholding.CatalogPercentage,
        withholding.Overridden,
        withholding.CityId,
        withholding.AppliesTo.ToString());

    /// <summary>La entrega por envío con forma fija, también en recogida (spec 2026-10-17 §7).</summary>
    public static ShippingDto ShippingDtoOf(this Quotation quotation) => new(
        quotation.IsStorePickup,
        quotation.CarrierId is { } carrierId
            ? new ShippingCarrierDto(carrierId, quotation.CarrierName ?? string.Empty)
            : null,
        quotation.FreightChargeMode?.ToString(),
        quotation.FreightAmount,
        quotation.FreightTaxPercentage,
        quotation.FreightSubtotal,
        quotation.FreightTaxAmount);

    internal static FinalConsumerDto? ToFinalConsumerDto(FinalConsumerIdentity? finalConsumer) =>
        finalConsumer is null
            ? null
            : new FinalConsumerDto(finalConsumer.Name, finalConsumer.IdentificationNumber, finalConsumer.SimplifiedInvoice);

    private static QuotationBillingAccountDto? ToDto(QuotationBillingAccount? account) =>
        account is null
            ? null
            : new QuotationBillingAccountDto(
                account.CompanyId, account.BankName, account.AccountNumber, account.Currency, account.Country,
                account.CityId, account.ChargesVat);

    private static QuotationPartyDto ToDto(QuotationParty party) => new(
        party.Id.Value,
        party.Role.ToString(),
        party.Name,
        party.IdentificationNumber,
        party.Phone,
        party.Email,
        party.Address,
        party.DepartmentId,
        party.CityId,
        party.PersonType?.ToWireValue(),
        party.IdentificationType?.ToWireValue(),
        // Sólo una facturación pendiente (con nombre, sin país ni ciudad; spec 2026-11-27) viaja con null. Lo demás es el
        // país efectivo, y sin país es Colombia, como siempre: una fila sin nombre no es pendiente.
        party.IsCountryPending ? null : party.EffectiveCountry ?? QuotationPartyDetails.ColombiaCountryCode,
        party.CityName,
        party.RegionId,
        party.PostalCode);

    /// <summary>
    /// La fila del listado. <paramref name="hasItems"/>, <paramref name="requiresShipping"/> y <paramref name="order"/>
    /// llegan resueltos por el handler y no se leen del agregado: la busqueda del listado no trae las
    /// lineas (la tabla no las pinta) y el pedido vive en otra tabla, asi que <c>quotation.Items</c>
    /// aca esta vacia aunque la cotizacion tenga lineas.
    /// </summary>
    public static QuotationListItemDto ToListItemDto(
        this Quotation quotation,
        string? clientName,
        string? advisorName,
        bool hasItems,
        bool requiresShipping,
        Order? order) => new(
        quotation.Id.Value,
        quotation.QuotationNumber,
        quotation.ClientId,
        clientName,
        quotation.AdvisorId.Value,
        advisorName,
        quotation.Status.ToString(),
        quotation.CreatedAt,
        quotation.Currency,
        quotation.Total,
        quotation.CanBeSent,
        // Un proyecto sin precio tiene su línea en 0: cuenta como línea, pero el envío lo rechaza.
        hasItems && quotation.ValidUntil is not null && quotation.BillingAccount is not null
            && (quotation.Kind != QuotationKind.Project || quotation.ProjectScope is { IsComplete: true }),
        order?.Id.Value,
        order?.Status.ToString(),
        quotation.ShippingDtoOf(),
        requiresShipping,
        quotation.Kind.ToString(),
        quotation.ProjectPricingMode?.ToString());

    private static QuotationItemDto ToDto(QuotationItem item, PriceRounding rounding) => new(
        item.Id.Value,
        item.VariantId,
        item.ProductId,
        item.Quantity,
        item.UnitPrice,
        item.DiscountPercentage,
        item.DiscountAmount,
        item.DiscountedUnitPriceUnder(rounding),
        item.Subtotal,
        item.TaxPercentage,
        item.TaxAmount,
        item.Position,
        item.DiscountOrigin.ToString(),
        item.ProductCode,
        item.ProductName,
        item.Kind.ToString(),
        item.SalesUnit.ToString());

    /// <summary>El modo tal como viaja (nombre exacto del enum) al enum del dominio. El validador ya rechaza un
    /// nombre que no existe con el campo en <c>errors</c>; esto es el respaldo para quien llegue sin pasar por
    /// él: un 422 con código y no un 500. Ni números ni otra capitalización: el contrato son los tres nombres.</summary>
    public static FreightChargeMode? ToFreightChargeMode(string? mode, string errorPrefix)
    {
        if (mode is null)
        {
            return null;
        }

        if (Enum.GetNames<FreightChargeMode>().Contains(mode, StringComparer.Ordinal)
            && Enum.TryParse<FreightChargeMode>(mode, ignoreCase: false, out var parsed))
        {
            return parsed;
        }

        throw new QuotationsDomainException(
            $"{errorPrefix}.freight_charge_mode_invalid",
            $"'{mode}' is not a valid freight charge mode.");
    }

    public static QuotationParties ToDomain(this QuotationPartiesRequest? request) =>
        request is null
            ? QuotationParties.Empty
            : new QuotationParties(
                request.Billing.ToDomain(),
                request.Shipping.ToDomain(),
                request.BillingUsesBusinessName,
                request.IsStorePickup,
                request.BillsToFinalConsumer,
                // BillingWithRetention del cuerpo no baja al dominio (spec impuestos por tipo §9.3): las retenciones
                // salen de la foto de tasas, no de un interruptor.
                BillingVatSurplus: request.BillingVatSurplus);

    internal static QuotationPartyDetails? ToDomain(this QuotationPartyRequest? request) =>
        request is null
            ? null
            : new QuotationPartyDetails
            {
                Name = request.Name,
                IdentificationNumber = request.IdentificationNumber,
                PersonType = PartyFiscalTypesParser.ParsePersonType(request.PersonType),
                IdentificationType = PartyFiscalTypesParser.ParseIdentificationType(request.IdentificationType),
                Phone = request.Phone,
                Email = request.Email,
                Address = request.Address,
                DepartmentId = request.DepartmentId,
                CityId = request.CityId,
                Country = request.Country,
                CityName = request.CityName,
                RegionId = request.RegionId,
                PostalCode = request.PostalCode
            };
}
