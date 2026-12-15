using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record ReturnProjectToEstimationCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, ReturnToEstimationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// El líder devuelve la cotización al estimador (spec 2026-12-15 §2): sólo en borrador y desde «en precio» o «lista». Reabre el
/// alcance para que el estimador lo edite, y la nota queda en la fila de historial. No avisa a nadie (D-13); con tarea de estimación
/// publica <see cref="ProjectQuotationEventNames.ReturnedToEstimation"/> para que Soporte la reabra.
/// </summary>
public sealed class ReturnProjectToEstimationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<ReturnToEstimationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<ReturnProjectToEstimationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        ReturnProjectToEstimationCommand command, CancellationToken cancellationToken)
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

        var returnedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        quotation.ReturnProjectToEstimation(returnedBy, now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.ReturnedToEstimation,
            returnedBy,
            QuotationChangeSummary.ProjectReturnedToEstimation(command.Request.Note),
            now));
        if (quotation.ProjectEstimationTaskId is not null)
        {
            lifecycleEvents.PublishProjectReturnedToEstimation(quotation, now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.returned_to_estimation",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
