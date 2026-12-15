using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record MarkProjectReadyCommand(Guid TenantId, Guid QuotationId, long ExpectedVersion)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// «Lista para enviar» (spec 2026-12-15 de precio): el líder deja la cotización lista para el cliente. Con huecos el agregado lanza
/// <see cref="ProjectPricingIncompleteException"/> con la misma lista que el detalle trae en <c>missing[]</c> y no cambia nada. Con el
/// precio completo pasa a <c>Ready</c>, deja su fila de historial y su auditoría, todo en la misma transacción que el cambio.
/// </summary>
public sealed class MarkProjectReadyHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    ProjectQuotationComposer composer)
    : ICommandHandler<MarkProjectReadyCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        MarkProjectReadyCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        var markedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        quotation.MarkProjectReady(markedBy, now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.MarkedReady,
            markedBy,
            QuotationChangeSummary.ProjectMarkedReady(),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.marked_ready",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
