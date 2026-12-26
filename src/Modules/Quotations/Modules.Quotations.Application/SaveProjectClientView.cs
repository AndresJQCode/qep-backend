using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record SaveProjectClientViewCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, SaveProjectClientViewRequest Request)
    : ICommand<ProjectClientViewDto>;

/// <summary>
/// El líder cambia lo que ve el cliente: el precio de cada fase, las horas y la duración (spec 2026-12-15 de precio, D-10 y D-12). Sólo en borrador
/// y en «precio» o «lista»; sube la versión pero no deja fila de historial (se guarda mientras se trabaja) y sí su auditoría, en la
/// misma transacción. Devuelve la vista, no el detalle: es lo que la pantalla 5 repinta.
/// </summary>
public sealed class SaveProjectClientViewHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationCustomerLookup customers,
    ITenantDirectory tenantDirectory,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<SaveProjectClientViewRequest> validator)
    : ICommandHandler<SaveProjectClientViewCommand, ProjectClientViewDto>
{
    public async Task<ProjectClientViewDto> HandleAsync(
        SaveProjectClientViewCommand command, CancellationToken cancellationToken)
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

        var changedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        quotation.SetProjectClientView(
            new ProjectClientViewSettings(
                command.Request.ShowPhasePrices!.Value,
                command.Request.ShowHours!.Value,
                command.Request.ShowSchedule ?? quotation.ProjectPricing?.ClientView.ShowSchedule ?? false),
            changedBy,
            now);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.client_view_changed",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await ProjectClientViews.ComposeAsync(
            quotation, command.TenantId, customers, tenantDirectory, cancellationToken);
    }
}
