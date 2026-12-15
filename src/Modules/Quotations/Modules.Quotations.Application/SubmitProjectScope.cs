using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record SubmitProjectScopeCommand(Guid TenantId, Guid QuotationId, long ExpectedVersion)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// «Pasar a precio» (spec 2026-12-15 §2, CA-4): el estimador, o quien gestiona, entrega el alcance al líder. Con huecos el agregado
/// lanza <see cref="ProjectPlanScopeIncompleteException"/> con la misma lista que el detalle trae en <c>missing[]</c> y no cambia
/// nada. Con el alcance completo pasa a <c>Pricing</c>, deja su fila de historial y escribe el evento para la campanita del líder,
/// todo en la misma transacción que el cambio: sale con el <c>SaveChanges</c> o no sale.
/// </summary>
public sealed class SubmitProjectScopeHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    ProjectQuotationComposer composer)
    : ICommandHandler<SubmitProjectScopeCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        SubmitProjectScopeCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        var submittedBy = await ProjectQuotationAccess.EnsureScopeEditorAsync(
            executionContext, membershipDirectory, quotation, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        var now = clock.UtcNow;
        quotation.SubmitProjectScope(submittedBy, now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.ScopeSubmitted,
            submittedBy,
            QuotationChangeSummary.ProjectScopeSubmitted(),
            now));
        lifecycleEvents.PublishProjectScopeSubmitted(quotation, submittedBy, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.scope_submitted",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
