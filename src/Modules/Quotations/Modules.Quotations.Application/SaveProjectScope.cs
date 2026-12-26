using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record SaveProjectScopeCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, SaveProjectScopeRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Guarda el alcance entero mientras se estima (spec 2026-12-15 §2, CA-1 y CA-3). Lo guarda quien gestiona o el estimador de la
/// cotización con sólo <c>projects.read</c>; otro lector es 403. Los precios, valores y tipos de servicio no llegan en el cuerpo: el
/// agregado los conserva por id de lo ya guardado. Guardar sube la versión pero no deja fila de historial (se guarda mientras se
/// escribe, D-12); la auditoría sí registra cada guardado. El primero con horas de una cotización con tarea de estimación publica
/// <see cref="ProjectQuotationEventNames.EstimationStarted"/>.
/// </summary>
public sealed class SaveProjectScopeHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IProjectRoleDirectory roleDirectory,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<SaveProjectScopeRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<SaveProjectScopeCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        SaveProjectScopeCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        var savedBy = await ProjectQuotationAccess.EnsureScopeEditorAsync(
            executionContext, membershipDirectory, quotation, cancellationToken);
        // Quien no edita el alcance no se entera de qué campos fallan: primero la autorización, luego el cuerpo.
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        var scope = ToScope(command.Request, quotation.ProjectPlan!.Scope);
        await ProjectPlanRoles.EnsureKnownAsync(
            roleDirectory, command.TenantId, scope, quotation.ProjectPlan!.Scope, cancellationToken);
        var now = clock.UtcNow;
        if (quotation.ReplaceProjectPlanScope(scope, savedBy, now))
        {
            // El primer guardado con horas de una cotización con tarea de estimación (D-12): la tarea pasa a «en curso». Sale en la
            // misma transacción que el guardado, o no sale.
            lifecycleEvents.PublishProjectEstimationStarted(quotation, now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.scope_saved",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }

    // El validador ya garantizó que nada es nulo donde importa; el dominio es la red. Los precios quedan en null: el agregado los
    // toma de lo guardado por id. La duración, en cambio, sí la decide quien guarda: sólo si la clave no viene se toma la de la fase
    // guardada con ese id.
    private static ProjectPlanScope ToScope(SaveProjectScopeRequest request, ProjectPlanScope saved)
    {
        var savedDurations = saved.Phases.ToDictionary(phase => phase.Id, phase => phase.DurationBusinessDays);

        int? DurationOf(ProjectPlanPhaseRequest phase)
        {
            var choice = ProjectPhaseDurationChoice.Read(phase.DurationBusinessDays);
            return choice.Keeps ? savedDurations.GetValueOrDefault(phase.Id!.Value) : choice.Days;
        }

        return ProjectPlanScope.Create(
            [.. request.Phases!.Select(phase => new ProjectPlanPhase(
                phase!.Id!.Value,
                (phase.Name ?? string.Empty).Trim(),
                phase.Optional!.Value,
                [.. phase.Items!.Select(ToItem)],
                DurationBusinessDays: DurationOf(phase)))],
            [.. request.Items!.Select(ToItem)],
            (request.Assumptions ?? string.Empty).Trim(),
            (request.Exclusions ?? string.Empty).Trim());
    }

    private static ProjectPlanItem ToItem(ProjectPlanItemRequest? item) =>
        new(
            item!.Id!.Value,
            (item.Text ?? string.Empty).Trim(),
            string.IsNullOrWhiteSpace(item.Detail) ? null : item.Detail.Trim(),
            [.. item.Estimates!.Select(estimate => new ProjectPlanEstimate(estimate!.RoleId!.Value, estimate.Hours!.Value))]);
}
