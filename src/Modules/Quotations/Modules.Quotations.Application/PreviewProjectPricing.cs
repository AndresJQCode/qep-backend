using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>El mismo cuerpo que <see cref="SaveProjectPricingCommand"/> sin <c>If-Match</c>: el cálculo previo no compite con nadie
/// porque no escribe.</summary>
public sealed record PreviewProjectPricingQuery(Guid TenantId, Guid QuotationId, SaveProjectPricingRequest Request)
    : IQuery<ProjectPlanPricingDto>;

/// <summary>
/// El precio que quedaría si se guardara el cuerpo, sin persistir nada (spec 2026-12-15 de precio, CA-4). Aplica en memoria los mismos
/// pasos que el guardado (<see cref="ProjectPricingApplication"/>) sobre un agregado leído **sin rastreo**, con los mismos métodos de
/// dominio, así que da lo mismo campo a campo y los errores salen con el mismo código. Sin historial, auditoría ni
/// <c>SaveChangesAsync</c>, y la versión que viaja es la guardada: la pantalla nunca debe mandar en <c>If-Match</c> una versión que
/// sólo existió en este cálculo.
/// </summary>
public sealed class PreviewProjectPricingHandler(
    IQuotationRepository repository,
    IQuotationCompanyLookup companyLookup,
    IQuotationProductPricingLookup pricingLookup,
    IProjectServiceTypeDirectory serviceTypeDirectory,
    IProjectRoleDirectory roleDirectory,
    IQuotationWithholdingLookup withholdingLookup,
    IQuotationGeographyLookup geographyLookup,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<SaveProjectPricingRequest> validator,
    ProjectQuotationComposer composer)
    : IQueryHandler<PreviewProjectPricingQuery, ProjectPlanPricingDto>
{
    public async Task<ProjectPlanPricingDto> HandleAsync(
        PreviewProjectPricingQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);
        // Sin rastreo: el cálculo muta el agregado en memoria, así que la lectura no puede dejar nada en el change tracker que un
        // SaveChangesAsync del mismo scope llegue a persistir.
        var quotation = await ProjectQuotationLoader.LoadUntrackedAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        var previewedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, query.TenantId, cancellationToken);

        await ProjectPricingApplication.ApplyAsync(
            quotation, query.Request, query.TenantId, companyLookup, pricingLookup, serviceTypeDirectory, roleDirectory,
            withholdingLookup, geographyLookup, tenantClock, previewedBy, clock.UtcNow, cancellationToken);

        return await composer.ComposePricingAsync(query.TenantId, quotation, cancellationToken);
    }
}
