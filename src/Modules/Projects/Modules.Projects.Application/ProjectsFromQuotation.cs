using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que comparten la vista previa y la creación (como <c>ServiceVariantResolver</c> con los tipos de servicio): la cotización existe,
/// es de proyecto y está aprobada, y todavía no tiene proyecto. En este orden: 404 <c>projects.quotation.not_found</c>, 422
/// <c>projects.project.quotation_not_approved</c> (sin plan o no <c>Approved</c>) y 409 <c>projects.project.quotation_has_project</c>.
/// La vista previa también responde 409 a una cotización que ya tiene proyecto: la pantalla no podría crearlo.
/// </summary>
public sealed class ProjectQuotationGate(IProjectsQuotationSource quotations, IProjectRepository projects)
{
    public async Task<ProjectsQuotationFacts> LoadAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var facts = await quotations.FindAsync(tenantId, quotationId, cancellationToken)
            ?? throw ProjectsNotFound.Quotation(quotationId);
        if (!facts.HasProjectPlan || !facts.IsApproved || facts.Scope is null)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.QuotationNotApproved,
                "Only an approved project quotation can become a project.");
        }

        if (await projects.FindIdForQuotationAsync(tenantId, quotationId, cancellationToken) is { } existing)
        {
            throw new ProjectQuotationHasProjectException(existing);
        }

        return facts;
    }
}

/// <summary>De lo que Proyectos lee de la cotización al alcance cotizado que se congela. Es lo único que aplica una regla: las fases
/// obligatorias van con <c>Accepted = true</c>; una opcional sólo si el cliente la aceptó al aprobar. Qué fases son épica lo decide
/// <see cref="QuotedScope.IncludedPhases"/>, una sola fuente para la vista previa y la creación.</summary>
internal static class QuotedScopeMapping
{
    public static QuotedScope From(ProjectsQuotationFacts facts)
    {
        var scope = facts.Scope!;
        var accepted = facts.AcceptedOptionalPhaseIds.ToHashSet();
        return new QuotedScope(
            scope.Phases.Select(phase => new QuotedPhase(
                phase.Id, phase.Name, phase.Optional, !phase.Optional || accepted.Contains(phase.Id), phase.Items.Select(ToItem).ToList())).ToList(),
            scope.Items.Select(ToItem).ToList(),
            scope.Assumptions,
            scope.Exclusions);
    }

    private static QuotedItem ToItem(ProjectsQuotationItem item) => new(
        item.Id,
        item.Text,
        item.Detail,
        item.ServiceTypeId,
        item.Estimates.Select(estimate => new QuotedEstimate(estimate.RoleId, estimate.Hours)).ToList());
}

public sealed record GetProjectQuotationPreviewQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectPreviewDto>;

/// <summary>La vista previa de crear el proyecto (spec 2026-12-19): las épicas y las historias que nacerán, las fases opcionales que no
/// y el líder como responsable sugerido si puede serlo.</summary>
public sealed class GetProjectQuotationPreviewHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ProjectQuotationGate gate,
    IProjectsMemberDirectory members)
    : IQueryHandler<GetProjectQuotationPreviewQuery, ProjectPreviewDto>
{
    public async Task<ProjectPreviewDto> HandleAsync(GetProjectQuotationPreviewQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Manage, cancellationToken);
        var facts = await gate.LoadAsync(query.TenantId, query.QuotationId, cancellationToken);
        var scope = QuotedScopeMapping.From(facts);
        var lead = await members.IsEligibleAsync(query.TenantId, facts.LeadMemberId, cancellationToken)
            ? facts.LeadMemberId
            : (Guid?)null;

        return new ProjectPreviewDto(
            facts.Number,
            facts.Name ?? facts.Number,
            facts.CustomerName ?? ProjectBoardComposer.NoName,
            lead,
            scope.IncludedPhases
                .Select(phase => new ProjectPreviewEpicDto(
                    phase.Id, phase.Name, phase.Items.Select(item => new ProjectPreviewStoryDto(item.Id, item.Text)).ToList()))
                .ToList(),
            scope.ExcludedOptionalPhases.Select(phase => new ProjectPreviewPhaseDto(phase.Id, phase.Name)).ToList());
    }
}

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. Las claves son
/// <c>Name</c>, <c>QuotationId</c> y <c>ResponsibleMemberId</c>; el 422 las lleva en minúscula inicial por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class CreateProjectFromQuotationValidator : AbstractValidator<CreateProjectFromQuotationRequest>
{
    public CreateProjectFromQuotationValidator()
    {
        RuleFor(request => request.QuotationId)
            .Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Elige la cotización.");
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name!.Trim().Length <= Project.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {Project.NameMaxLength} caracteres.");
        RuleFor(request => request.ResponsibleMemberId)
            .Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Elige el responsable del proyecto.");
    }
}

public sealed record CreateProjectFromQuotationCommand(Guid TenantId, CreateProjectFromQuotationRequest Request)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Crea el proyecto de una cotización aprobada (spec 2026-12-19): copia el alcance aprobado, sin precios, como alcance cotizado
/// inmutable, una épica por fase incluida y una historia por ítem en <c>ToDo</c>. El proyecto y su auditoría se guardan juntos por
/// <see cref="IProjectsAuditPublisher"/> (la entrada se acumula en el <c>DbContext</c> del módulo): no por <c>IAuditRecorder</c>, cuya
/// entrada se perdería sin error. Dos creaciones a la vez sobre la misma cotización las separa el índice único, que la unidad de trabajo
/// traduce a 409.
/// </summary>
public sealed class CreateProjectFromQuotationHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    ProjectQuotationGate gate,
    IProjectsMemberDirectory members,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<CreateProjectFromQuotationRequest> validator,
    ProjectsCaller caller,
    ProjectBoardComposer composer)
    : ICommandHandler<CreateProjectFromQuotationCommand, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(CreateProjectFromQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var request = command.Request;
        var facts = await gate.LoadAsync(command.TenantId, request.QuotationId!.Value, cancellationToken);
        var responsibleId = request.ResponsibleMemberId!.Value;
        if (!await members.IsEligibleAsync(command.TenantId, responsibleId, cancellationToken))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ResponsibleNotEligible,
                "The responsible member must be an active member who can work on projects.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ResponsibleMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."],
                });
        }

        // Quien crea sin membresía activa sigue pudiendo crear: la fila Created de cada historia sale sin actor.
        var actorMemberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var project = Project.CreateFromQuotation(
            command.TenantId,
            request.Name!,
            responsibleId,
            new ProjectQuotationOrigin(facts.Id, facts.Number, facts.ClientId, facts.CustomerName ?? ProjectBoardComposer.NoName),
            QuotedScopeMapping.From(facts),
            actorMemberId,
            now);
        projects.Add(project);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ProjectCreated,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ["name", "responsibleMemberId", "quotationId", "epics", "stories"],
            now);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ResourceConflictException conflict)
            when (conflict.Code == ProjectsErrorCodes.QuotationHasProject && conflict is not ProjectQuotationHasProjectException)
        {
            // El índice único separó dos creaciones a la vez: la ganadora ya está guardada; se relee por el repositorio para dar su id.
            if (await projects.FindIdForQuotationAsync(command.TenantId, request.QuotationId!.Value, cancellationToken) is { } winner)
            {
                throw new ProjectQuotationHasProjectException(winner, conflict);
            }

            throw;
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }
}
