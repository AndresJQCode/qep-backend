using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// El documento que quedaría si se guardara el borrador del editor, sin persistir nada. Mismo
/// cuerpo que <see cref="SaveQuotationCommand"/> salvo el <c>If-Match</c>: el cálculo previo no
/// compite con nadie porque no escribe.
/// </summary>
public sealed record PreviewQuotationQuery(
    Guid TenantId,
    Guid QuotationId,
    DateOnly? ValidUntil,
    string? PaymentMethod,
    string? Notes,
    QuotationPartiesRequest? Parties,
    QuotationBillingAccountRequest? BillingAccount,
    IReadOnlyList<QuotationItemAddition> Items,
    int? GlobalScaleFloor,
    bool IsRetail,
    ShippingRequest? Shipping = null,
    OperationCityChoice OperationCity = default,
    IReadOnlyList<WithholdingPercentageRequest>? WithholdingPercentages = null,
    IReadOnlyList<string>? ClearedWithholdingTypes = null,
    Guid? BillingCompanyId = null,
    ProjectScopeRequest? Project = null,
    // Spec 2026-12-05: el medio de pago del cuerpo, sin validar; ver PaymentModeChoice.
    string? PaymentMode = null) : IQuery<QuotationDto>, IQuotationEdits;

/// <summary>Las mismas reglas que el guardado salvo el documento de la facturación, que el cálculo
/// previo no exige: corre mientras la persona escribe (ver <c>Quotation.EnsureBillingIdentified</c>).</summary>
public sealed class PreviewQuotationValidator()
    : QuotationEditsValidator<PreviewQuotationQuery>(requireBillingIdentification: false);

/// <summary>
/// Aplica en memoria los mismos pasos que el guardado sobre un agregado leído **sin rastreo**, con
/// los mismos métodos de dominio, así que los errores salen con el mismo código. Sin historial,
/// auditoría, outbox ni <c>SaveChangesAsync</c>.
///
/// La versión que vuelve es la guardada: la pantalla nunca debe mandar en <c>If-Match</c> una
/// versión que sólo existió en este cálculo — mismo motivo y misma solución que
/// <c>PreviewOrderEditsHandler</c> (PreviewOrderEdits.cs:71,:111).
/// </summary>
public sealed class PreviewQuotationHandler(
    IQuotationRepository repository,
    IQuotationCompanyLookup companyLookup,
    IQuotationProductPricingLookup pricingLookup,
    IQuotationSettingsStore settingsStore,
    ITenantPriceRounding priceRounding,
    ShippingResolver shippingResolver,
    IQuotationWithholdingLookup withholdingLookup,
    IQuotationGeographyLookup geographyLookup,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<PreviewQuotationQuery> validator,
    ITenantModules tenantModules)
    : IQueryHandler<PreviewQuotationQuery, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        PreviewQuotationQuery query,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, QuotationsPermissions.QuotationManage);
        if (await ProjectIgnoredShipping.WouldFailAsync(
            repository, query.Shipping, query.TenantId, query.QuotationId, cancellationToken))
        {
            query = query with { Shipping = null };
        }

        await validator.ValidateAndThrowAsync(query, cancellationToken);

        // Sin rastreo: el cálculo muta el agregado en memoria, así que la lectura no puede dejar
        // nada en el change tracker que un SaveChangesAsync del mismo scope llegue a persistir.
        var quotation = await repository.FindUntrackedAsync(
            query.TenantId, new QuotationId(query.QuotationId), cancellationToken)
            ?? throw QuotationNotFound.For(query.QuotationId);
        await ProjectModuleGuard.EnsureAsync(
            tenantModules, query.TenantId, quotation.Kind, cancellationToken);
        ProjectPlanGuard.EnsureNone(quotation);

        QuotationEditable.Ensure(quotation);

        var storedVersion = quotation.Version;

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, query.TenantId, cancellationToken);

        await QuotationEditsApplication.ApplyAsync(
            quotation, query, query.TenantId, companyLookup, pricingLookup, settingsStore, priceRounding,
            shippingResolver,
            QuotationWithholdingContext.For(withholdingLookup, geographyLookup, tenantClock, query.TenantId, quotation),
            updatedBy, clock.UtcNow, cancellationToken);

        return quotation.ToDto() with { Version = storedVersion };
    }
}
