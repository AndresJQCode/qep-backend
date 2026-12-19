using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// La membresía activa de quien llama, resuelta una vez por request (calco de <c>PipelineCaller</c>): la actividad de una historia se
/// atribuye a una membresía, no a un usuario. <see cref="FindAsync"/> devuelve <c>null</c> sin membresía activa; <see cref="RequireAsync"/>
/// responde 403 <c>authorization.denied</c> porque sin ella no hay a quién atribuir el cambio (como <c>QuotationAdvisorResolver</c>).
/// </summary>
public sealed class ProjectsCaller(IMembershipDirectory membershipDirectory, IExecutionContext executionContext)
{
    private Guid? _tenantId;
    private Guid? _memberId;

    public async Task<Guid?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (_tenantId != tenantId)
        {
            _memberId = await membershipDirectory.FindActiveMembershipIdAsync(executionContext.SubjectId, tenantId, cancellationToken);
            _tenantId = tenantId;
        }

        return _memberId;
    }

    public async Task<Guid> RequireAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await FindAsync(tenantId, cancellationToken) ?? throw ProjectsAuthorization.Denied();
}

/// <summary>Lo que quien lo pide puede hacer sobre el tablero. Viaja por nombre: el frontend tiene el diccionario.</summary>
public enum ProjectBoardAction
{
    MoveStory,
    EditStory,
}

/// <summary>Una sola fuente de <c>allowedActions</c> para el tablero y el detalle de una historia (calco de <c>ProjectQuotationActions</c>):
/// ambos ofrecen mover y editar con <c>projects.work</c> y nada sin él. La pantalla no replica la regla de permisos.</summary>
public static class ProjectBoardActions
{
    public static IReadOnlyList<string> For(IExecutionContext executionContext) =>
        executionContext.HasPermission(ProjectsPermissions.Work)
            ? [nameof(ProjectBoardAction.MoveStory), nameof(ProjectBoardAction.EditStory)]
            : [];
}

/// <summary>El detalle de una historia con la versión del proyecto que lo protege: el endpoint la pone en el <c>ETag</c> y deja el cuerpo
/// con la forma del contrato.</summary>
public sealed record ProjectStoryResult(ProjectStoryDetailDto Story, long Version);

/// <summary>
/// El detalle de una historia tal como el panel lo dibuja, compartido por leer, editar y mover: una sola llamada a
/// <c>FindNamesAsync</c> con el responsable, los actores y los miembros de las asignaciones; los tipos de servicio sólo si el ítem
/// cotizado trae uno. El ítem cotizado sale de la foto inmutable del alcance (<see cref="QuotedScope"/>), nunca de la historia: editarla
/// no lo cambia.
/// </summary>
public sealed class ProjectStoryDetailComposer(
    IExecutionContext executionContext,
    IProjectsMemberDirectory members,
    IServiceTypeRepository serviceTypes)
{
    private const string NoName = "Sin nombre";

    public async Task<ProjectStoryResult> ComposeAsync(
        Guid tenantId,
        Project project,
        ProjectStory story,
        IReadOnlyList<ProjectStoryActivity> activity,
        CancellationToken cancellationToken)
    {
        var memberIds = activity
            .SelectMany(row => new[] { row.ActorMemberId, row.FromMemberId, row.ToMemberId })
            .Append(story.AssigneeMemberId)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        var names = await members.FindNamesAsync(tenantId, memberIds, cancellationToken);

        string? NameOf(Guid? id) => id is { } value ? names.GetValueOrDefault(value) ?? NoName : null;

        var located = story.SourceItemId is { } itemId ? project.QuotedScope?.Locate(itemId) : null;
        StoryQuotedItemDto? quotedItem = null;
        if (located is { } found)
        {
            string? serviceTypeName = null;
            if (found.Item.ServiceTypeId is { } typeId)
            {
                serviceTypeName = (await serviceTypes.ListAsync(tenantId, cancellationToken))
                    .FirstOrDefault(type => type.Id == typeId)?.Name;
            }

            quotedItem = new StoryQuotedItemDto(found.Item.Text, found.Item.Detail, found.Phase?.Name, serviceTypeName);
        }

        var detail = new ProjectStoryDetailDto(
            story.Id,
            story.Key,
            story.Title,
            story.Description,
            story.Column.ToString(),
            story.EpicId,
            story.AssigneeMemberId,
            story.AssigneeMemberId is { } assignee ? names.GetValueOrDefault(assignee) : null,
            story.DueDate,
            story.OutOfScope,
            quotedItem,
            story.Criteria.Select(criterion => new AcceptanceCriterionDto(criterion.Id, criterion.Text, criterion.Done)).ToList(),
            activity
                .Select(row => new StoryActivityDto(
                    row.OccurredAt,
                    NameOf(row.ActorMemberId) ?? NoName,
                    row.Kind.ToString(),
                    row.Kind == StoryActivityKind.Moved ? row.FromColumn?.ToString() : row.Kind == StoryActivityKind.Assigned ? NameOf(row.FromMemberId) : null,
                    row.Kind == StoryActivityKind.Moved ? row.ToColumn?.ToString() : row.Kind == StoryActivityKind.Assigned ? NameOf(row.ToMemberId) : null))
                .ToList(),
            ProjectBoardActions.For(executionContext));
        return new ProjectStoryResult(detail, project.Version);
    }
}

public sealed record GetProjectStoryQuery(Guid TenantId, Guid ProjectId, Guid StoryId) : IQuery<ProjectStoryResult>;

/// <summary>El detalle de una historia (spec 2026-12-19). Un proyecto o una historia que no están en el tenant: 404
/// <c>projects.project.not_found</c> / <c>projects.story.not_found</c>; la ruta de otra empresa ya fue 403 por
/// <see cref="ProjectsAuthorization"/>.</summary>
public sealed class GetProjectStoryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectStoryDetailComposer composer)
    : IQueryHandler<GetProjectStoryQuery, ProjectStoryResult>
{
    public async Task<ProjectStoryResult> HandleAsync(GetProjectStoryQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        var story = project.Stories.FirstOrDefault(candidate => candidate.Id == query.StoryId)
            ?? throw ProjectsNotFound.Story(query.StoryId);
        var activity = await projects.ListActivityAsync(query.TenantId, story.Id, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, project, story, activity, cancellationToken);
    }
}

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. Valida el cuerpo y
/// no el comando para que la ruta del error sea <c>Criteria[0].Text</c> (calco de <see cref="ReplaceProjectRolesValidator"/>); el
/// 422 las lleva en camelCase por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class UpdateProjectStoryValidator : AbstractValidator<UpdateProjectStoryRequest>
{
    public UpdateProjectStoryValidator()
    {
        RuleFor(request => request.Title)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el título de la historia.")
            .Must(title => title!.Trim().Length <= ProjectStory.TitleMaxLength)
            .WithMessage($"El título admite hasta {ProjectStory.TitleMaxLength} caracteres.");
        RuleFor(request => request.Description)
            .Must(description => description!.Trim().Length <= ProjectStory.DescriptionMaxLength)
            .When(request => request.Description is not null)
            .WithMessage($"La historia de usuario admite hasta {ProjectStory.DescriptionMaxLength} caracteres.");
        RuleFor(request => request.AssigneeMemberId)
            .NotEqual(Guid.Empty)
            .When(request => request.AssigneeMemberId is not null);
        RuleFor(request => request.EpicId)
            .NotEqual(Guid.Empty)
            .When(request => request.EpicId is not null);
        RuleFor(request => request.Criteria)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Envía la lista de criterios, aunque esté vacía.")
            .Must(criteria => criteria!.Count <= ProjectStory.MaxCriteria)
            .WithMessage($"Puedes guardar hasta {ProjectStory.MaxCriteria} criterios.");
        RuleForEach(request => request.Criteria)
            .NotNull()
            .ChildRules(criterion =>
            {
                criterion.RuleFor(item => item!.Id)
                    .NotEqual(Guid.Empty)
                    .When(item => item!.Id is not null);
                criterion.RuleFor(item => item!.Text)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Escribe el criterio.")
                    .Must(text => text!.Trim().Length <= AcceptanceCriterion.TextMaxLength)
                    .WithMessage($"Cada criterio admite hasta {AcceptanceCriterion.TextMaxLength} caracteres.");
            });
    }
}

/// <summary>La columna es uno de los nombres de <see cref="StoryColumn"/>, sin distinguir mayúsculas y nunca un número (un
/// <c>Enum.TryParse</c> aceptaría «2»). Clave <c>column</c>.</summary>
public sealed class MoveProjectStoryValidator : AbstractValidator<MoveProjectStoryRequest>
{
    public MoveProjectStoryValidator() =>
        RuleFor(request => request.Column)
            .Must(column => MoveProjectStoryColumn.TryParse(column, out _))
            .WithMessage($"Usa una de: {string.Join(", ", Enum.GetNames<StoryColumn>())}.");
}

internal static class MoveProjectStoryColumn
{
    /// <summary>Por nombre y no con <c>Enum.TryParse</c>, que aceptaría «2» y números fuera de rango.</summary>
    public static bool TryParse(string? value, out StoryColumn column)
    {
        column = default;
        var name = string.IsNullOrWhiteSpace(value)
            ? null
            : Enum.GetNames<StoryColumn>()
                .FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return false;
        }

        column = Enum.Parse<StoryColumn>(name);
        return true;
    }
}
