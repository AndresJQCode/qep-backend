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
                    phase.Id, phase.Name, phase.Items.Select(ToStory).ToList()))
                .ToList(),
            scope.ExcludedOptionalPhases.Select(phase => new ProjectPreviewPhaseDto(phase.Id, phase.Name)).ToList(),
            scope.Items.Select(ToStory).ToList());
    }

    private static ProjectPreviewStoryDto ToStory(QuotedItem item) => new(item.Id, item.Text);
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
        RuleFor(request => request.Name).ProjectName();
        RuleFor(request => request.ResponsibleMemberId).ResponsibleMember();
    }
}

public sealed record CreateProjectFromQuotationCommand(Guid TenantId, CreateProjectFromQuotationRequest Request)
    : ICommand<ProjectBoardDto>;

/// <summary>
/// Crea el proyecto de una cotización aprobada (spec 2026-12-19): copia el alcance aprobado, sin precios, como alcance cotizado
/// inmutable, una épica por fase incluida y una historia por ítem en <c>ToDo</c>. El proyecto y su auditoría se guardan juntos por
/// <see cref="IProjectsAuditPublisher"/> (la entrada se acumula en el <c>DbContext</c> del módulo): no por <c>IAuditRecorder</c>, cuya
/// entrada se perdería sin error. Dos creaciones a la vez sobre la misma cotización las separa el índice único, que la unidad de trabajo
/// traduce a 409. Si en cambio el guardado pierde por un interbloqueo (la unidad de trabajo lo traduce a 412, tarjeta 682), se relee: con
/// un proyecto de la cotización ya guardado responde el mismo 409 con su id; sin él relanza el 412.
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
            throw ProjectWriteRules.ResponsibleNotEligible();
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
            await ThrowIfSomeoneWonAsync(command.TenantId, request.QuotationId!.Value, conflict, cancellationToken);
            throw;
        }
        catch (RequestConcurrencyException race)
        {
            // Un interbloqueo o una falla de serialización al guardar (la unidad de trabajo los traduce a 412, sin saber si hay ganador): si la
            // otra creación ya dejó su proyecto, esta perdió la carrera y recibe el 409 con su id; si no, no hay proyecto que nombrar y el
            // 412 sigue, porque quien llama puede reintentar.
            await ThrowIfSomeoneWonAsync(command.TenantId, request.QuotationId!.Value, race, cancellationToken);
            throw;
        }
        catch (ProjectsDomainException missing) when (missing.Code == ProjectsErrorCodes.CustomerNotFound)
        {
            // La unidad de trabajo no sabe qué formulario la llamó y marca el cliente; este caso de uso no tiene ese campo (D-1).
            throw ProjectWriteRules.QuotationCustomerNotFound();
        }

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }

    /// <summary>Relee al ganador de la carrera y, si ya hay un proyecto de la cotización, lanza el 409 con su id (la <paramref name="original"/>
    /// queda como causa). Sin ganador vuelve sin lanzar: quien llama sigue con <c>throw;</c>, que conserva la traza del original.</summary>
    private async Task ThrowIfSomeoneWonAsync(Guid tenantId, Guid quotationId, Exception original, CancellationToken cancellationToken)
    {
        if (await projects.FindIdForQuotationAsync(tenantId, quotationId, cancellationToken) is { } winner)
        {
            throw new ProjectQuotationHasProjectException(winner, original);
        }
    }
}
