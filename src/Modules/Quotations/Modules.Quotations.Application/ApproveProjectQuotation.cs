using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record ApproveProjectQuotationCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, ApproveProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Aprobar a mano (spec 2026-12-15 de aprobación): el cliente dijo que sí por teléfono, en una reunión o por otro medio, y el líder lo
/// registra. Orden: gestor (doble capa: tenant y permiso, más el módulo de proyectos) → validador → la cotización (404 si no es de
/// plan) → versión (412) → la guarda de aprobar (<c>not_editable</c>, <c>stage_invalid</c>, <c>pricing_incomplete</c>: el estado va
/// antes que los campos) → la fecha no es futura en la zona de la empresa → las fases son opcionales de esta cotización → el
/// agregado congela el plan de pagos. El historial, la auditoría y el evento van en la misma transacción que el cambio: dos
/// aprobaciones a la vez dejan una, porque la segunda cae por <c>Version</c> (412) y se lleva consigo su historial, su auditoría y su
/// evento. No crea pedido.
/// </summary>
public sealed class ApproveProjectQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IValidator<ApproveProjectQuotationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<ApproveProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        ApproveProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var request = command.Request;
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        // Los 422 de estado van antes que los de campo: no tiene sentido marcar la fecha de una cotización que no se puede aprobar.
        quotation.EnsureProjectApprovable();

        // «Hoy» es el de la empresa y no el de UTC: entre las 19:00 y la medianoche de Bogotá ya es «mañana» para el reloj del servidor.
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var approvedOn = request.ApprovedOn!.Value;
        if (approvedOn > calendar.Today)
        {
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(ApproveProjectQuotationRequest.ApprovedOn), "La fecha de aprobación no puede ser posterior a hoy.")]);
        }

        var accepted = ProjectAcceptedPhases.EnsureOptionalOf(quotation, request.AcceptedOptionalPhaseIds!);

        var recordedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var channel = ApproveProjectQuotationValidator.ParseMeansOfAPerson(request.Channel)!.Value;
        var now = calendar.UtcNow;
        quotation.ApproveProject(approvedOn, channel, accepted, recordedBy, now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Approved,
            recordedBy,
            QuotationChangeSummary.ProjectApproved(channel),
            now));
        lifecycleEvents.PublishProjectApproved(quotation, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.approved",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}

/// <summary>
/// Las fases opcionales que el cliente acepta al aprobar: tienen que ser fases opcionales de esta cotización. La comparten aprobar a
/// mano y aprobar por el enlace; el 422 cae en el campo <c>acceptedOptionalPhaseIds</c>, como el resto de la regla
/// (<see cref="AcceptedOptionalPhaseRules"/>).
/// </summary>
internal static class ProjectAcceptedPhases
{
    public static HashSet<Guid> EnsureOptionalOf(Quotation quotation, IEnumerable<Guid> acceptedOptionalPhaseIds)
    {
        var accepted = acceptedOptionalPhaseIds.ToHashSet();
        var optionalPhases = quotation.ProjectPlan!.Scope.Phases.Where(phase => phase.Optional).Select(phase => phase.Id).ToHashSet();
        if (!accepted.IsSubsetOf(optionalPhases))
        {
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(ApproveProjectQuotationRequest.AcceptedOptionalPhaseIds),
                    "Sólo puedes aceptar fases opcionales de esta cotización.")]);
        }

        return accepted;
    }
}
