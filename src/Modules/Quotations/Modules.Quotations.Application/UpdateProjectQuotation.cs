using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record UpdateProjectQuotationCommand(
    Guid TenantId, Guid QuotationId, long ExpectedVersion, UpdateProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>Edita la cabecera: el líder, el nombre, lo que pidió el cliente, el estimador y la fecha prometida. Con
/// <c>If-Match</c> (412 con la versión vieja): el último que guarda no pisa en silencio lo que otra persona cambió.</summary>
public sealed class UpdateProjectQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationProjectMembers projectMembers,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<UpdateProjectQuotationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<UpdateProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        UpdateProjectQuotationCommand command, CancellationToken cancellationToken)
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

        var leadId = request.LeadMemberId!.Value;
        var estimatorId = request.EstimatorMemberId!.Value;
        var tasksAvailable = await ProjectTaskAvailability.IsAvailableAsync(
            tenantModules, command.TenantId, cancellationToken);
        if (tasksAvailable
            && quotation.ProjectPlan!.EstimationTaskId is not null
            && quotation.ProjectPlan.EstimatorMemberId != estimatorId)
        {
            // D-11: con tarea de estimación el estimador es el responsable de la tarea, y un solo escritor lo cambia: el consumidor de
            // Soporte, cuando la tarea se reasigna. Antes de tocar el agregado. Con Soporte apagado nadie reasigna la tarea: la
            // cabecera cambia al estimador y el dominio desenlaza la tarea (tarjeta 512).
            throw new ValidationException(
                [new FluentValidation.Results.ValidationFailure(
                    nameof(UpdateProjectQuotationRequest.EstimatorMemberId),
                    "Cambia el responsable de la tarea de estimación en Tareas.")]);
        }

        // Sólo el id que cambia: quien ya estaba guardado y dejó de ser elegible no impide guardar el resto de la cabecera.
        await ProjectPlanMembers.EnsureEligibleAsync(
            projectMembers,
            command.TenantId,
            leadId,
            estimatorId,
            cancellationToken,
            checkLead: leadId != quotation.AdvisorId.Value,
            checkEstimator: estimatorId != quotation.ProjectPlan!.EstimatorMemberId);
        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var before = quotation.ProjectPlan!;
        var previousLead = quotation.AdvisorId;

        var header = new ProjectPlanHeader(
            request.Name!.Trim(), request.ClientRequest!.Trim(), estimatorId, request.PromisedOn);
        quotation.UpdateProjectPlanHeader(header, new MemberId(leadId), updatedBy, now, tasksAvailable);

        // Guardar sin cambiar nada de la cabecera no deja fila: una lista de «editó» vacíos esconde las ediciones que sí importan.
        var summary = QuotationChangeSummary.ProjectHeaderChanged(
            before.Name != header.Name,
            before.ClientRequest != header.ClientRequest,
            previousLead != quotation.AdvisorId,
            before.EstimatorMemberId != header.EstimatorMemberId,
            before.PromisedOn != header.PromisedOn);
        if (summary is not null)
        {
            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(), quotation.Id, QuotationHistoryEventType.Edited, updatedBy, summary, now));
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.updated",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
