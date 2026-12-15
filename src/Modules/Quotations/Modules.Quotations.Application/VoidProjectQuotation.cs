using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record VoidProjectQuotationCommand(Guid TenantId, Guid QuotationId, long ExpectedVersion)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Anula una cotización de proyecto con plan (spec 2026-12-15 §2). Es el mismo <see cref="Quotation.Void"/> que el de noviembre: queda
/// de sólo lectura y deja su fila de historial y su auditoría, con el mismo nombre de acción que <see cref="VoidQuotationHandler"/>.
/// </summary>
public sealed class VoidProjectQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    ProjectQuotationComposer composer)
    : ICommandHandler<VoidProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        VoidProjectQuotationCommand command, CancellationToken cancellationToken)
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

        var voidedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        quotation.Void(voidedBy, now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Voided,
            voidedBy,
            QuotationChangeSummary.Voided(),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            OriginQuotationVoiding.AuditAction,
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
