using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record SaveProjectPricingCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, SaveProjectPricingRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// El líder guarda el precio de una cotización con plan (spec 2026-12-15 de precio): fases y ítems, tarifas, soporte, plan de pagos,
/// empresa y vigencia, por <c>projects.manage</c> en borrador y en «precio» o «lista». Los pasos los comparte con la vista previa
/// (<see cref="ProjectPricingApplication"/>); lo que sólo hace el guardado es la versión esperada, la auditoría y confirmar. Guardar el
/// precio sube la versión pero no deja fila de historial (se guarda mientras se trabaja, D-12); la auditoría sí registra cada
/// guardado, en la misma transacción.
/// </summary>
public sealed class SaveProjectPricingHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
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
    : ICommandHandler<SaveProjectPricingCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        SaveProjectPricingCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        var savedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        await ProjectPricingApplication.ApplyAsync(
            quotation, command.Request, command.TenantId, companyLookup, pricingLookup, serviceTypeDirectory, roleDirectory,
            withholdingLookup, geographyLookup, tenantClock, savedBy, now, cancellationToken);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.pricing_saved",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
