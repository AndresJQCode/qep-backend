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
    LogTime,
    CreateStory,
    CreateEpic,
    RenameEpic,
    RecordDelivery,
    RevertDelivery,
    DeleteStory,
    AddOptionalPhase,
    Update,
    Pause,
    Resume,
    Close,
    Cancel,
    Reopen,
    EditSchedule,
    SetBaseline,
}

/// <summary>Las dos listas de acciones que viajan juntas: <c>allowedActions</c> (lo que se puede hacer ahora) y <c>pausedActions</c> (lo que se
/// podría hacer al reanudar; vacía si el proyecto no está pausado).</summary>
public sealed record ProjectActionLists(IReadOnlyList<string> Allowed, IReadOnlyList<string> Paused);

/// <summary>Una sola fuente de <c>allowedActions</c> y <c>pausedActions</c> para el tablero y el detalle de una historia (calco de
/// <c>ProjectQuotationActions</c>): ambos ofrecen mover, editar y registrar tiempo (<c>LogTime</c>: arrancar el cronómetro y registrar a mano,
/// que tienen el mismo permiso y la misma regla de estado) con <c>projects.work</c>; el tablero suma crear historia, crear y renombrar épicas,
/// agregar una fase opcional, editar el proyecto (<c>Update</c>), pausar, cerrar y cancelar con <c>projects.manage</c> y el detalle suma borrar cuando la historia se puede borrar. Sin permiso, nada.
/// El estado manda sobre el permiso y se decide sólo en <see cref="ByStatus"/>: con el proyecto pausado no se ofrece ninguna escritura del tablero
/// (sólo <c>Update</c>, <c>Resume</c>, <c>Close</c> y <c>Cancel</c>, con <c>projects.manage</c>) y lo que se ofrecería al reanudar va en
/// <c>pausedActions</c>, sin <c>Pause</c> ni lo que ya está permitido, para que la pantalla dibuje esos controles apagados con su motivo. Con el
/// proyecto terminado sólo queda <c>Reopen</c>, con <c>projects.manage</c>, en el tablero; el detalle, el cronograma y las épicas no ofrecen nada. La pantalla no replica la regla de permisos, la de estado ni la de borrado.</summary>
public static class ProjectBoardActions
{
    public static ProjectActionLists ForBoard(IExecutionContext executionContext, ProjectStatus status)
    {
        var active = new List<string>();
        AddWork(executionContext, active);
        List<string> resume = [];
        List<string> reopen = [];
        if (executionContext.HasPermission(ProjectsPermissions.Manage))
        {
            active.Add(nameof(ProjectBoardAction.CreateStory));
            active.Add(nameof(ProjectBoardAction.CreateEpic));
            active.Add(nameof(ProjectBoardAction.RenameEpic));
            active.Add(nameof(ProjectBoardAction.AddOptionalPhase));
            active.Add(nameof(ProjectBoardAction.Update));
            active.Add(nameof(ProjectBoardAction.Pause));
            active.Add(nameof(ProjectBoardAction.Close));
            active.Add(nameof(ProjectBoardAction.Cancel));
            resume.Add(nameof(ProjectBoardAction.Update));
            resume.Add(nameof(ProjectBoardAction.Resume));
            resume.Add(nameof(ProjectBoardAction.Close));
            resume.Add(nameof(ProjectBoardAction.Cancel));
            reopen.Add(nameof(ProjectBoardAction.Reopen));
        }

        return ByStatus(status, active, resume, reopen);
    }

    /// <summary><paramref name="canDelete"/> es la regla de borrado (permiso, alcance y tiempo); se consulta una vez por detalle, con el proyecto
    /// activo o pausado. Con el proyecto pausado el detalle no ofrece nada: mover, editar, registrar tiempo y borrar responderían 422
    /// <c>paused</c>.</summary>
    public static async Task<ProjectActionLists> ForStoryAsync(
        IExecutionContext executionContext, ProjectStatus status, Func<Task<bool>> canDelete)
    {
        var active = new List<string>();
        AddWork(executionContext, active);
        if (await canDelete())
        {
            active.Add(nameof(ProjectBoardAction.DeleteStory));
        }

        return ByStatus(status, active, [], []);
    }

    /// <summary>Las acciones del cronograma, con <c>projects.manage</c> y el proyecto en ejecución: <c>EditSchedule</c> (tarjeta 782) habilita
    /// <c>PUT …/schedule</c> (tarjeta 784) y <c>SetBaseline</c> (tarjeta 788, haya o no fechas) habilita <c>POST …/schedule/baseline</c>; las dos
    /// rutas piden <c>projects.manage</c>. El tablero y el detalle no las ofrecen. El <c>PUT</c> de una historia sigue con <c>projects.work</c> y su
    /// acción es <c>EditStory</c>.</summary>
    public static ProjectActionLists ForSchedule(IExecutionContext executionContext, ProjectStatus status)
    {
        List<string> active = [];
        if (executionContext.HasPermission(ProjectsPermissions.Manage))
        {
            active.Add(nameof(ProjectBoardAction.EditSchedule));
            active.Add(nameof(ProjectBoardAction.SetBaseline));
        }

        return ByStatus(status, active, [], []);
    }

    /// <summary>Las acciones de una épica (tarjeta 802), con <c>projects.manage</c> y el proyecto en ejecución. No van en las del tablero:
    /// <paramref name="canDeliver"/> es <see cref="Project.CanDeliverEpic"/> y <paramref name="canRevert"/>, que esté entregada sin un cobro
    /// vivo.</summary>
    public static IReadOnlyList<string> ForEpic(
        IExecutionContext executionContext, ProjectStatus status, bool canDeliver, bool canRevert)
    {
        List<string> active = [];
        if (executionContext.HasPermission(ProjectsPermissions.Manage))
        {
            if (canDeliver)
            {
                active.Add(nameof(ProjectBoardAction.RecordDelivery));
            }

            if (canRevert)
            {
                active.Add(nameof(ProjectBoardAction.RevertDelivery));
            }
        }

        return ByStatus(status, active, [], []).Allowed;
    }

    private static ProjectActionLists ByStatus(
        ProjectStatus status, List<string> active, List<string> whilePaused, List<string> whileFinished)
    {
        if (Project.IsFinishedStatus(status))
        {
            return new(whileFinished, []);
        }

        return status == ProjectStatus.Paused
            ? new(whilePaused, [.. active.Where(action => action != nameof(ProjectBoardAction.Pause) && !whilePaused.Contains(action))])
            : new(active, []);
    }

    private static void AddWork(IExecutionContext executionContext, List<string> actions)
    {
        if (executionContext.HasPermission(ProjectsPermissions.Work))
        {
            actions.Add(nameof(ProjectBoardAction.MoveStory));
            actions.Add(nameof(ProjectBoardAction.EditStory));
            actions.Add(nameof(ProjectBoardAction.LogTime));
        }
    }
}

/// <summary>El detalle de una historia con la versión del proyecto que lo protege: el endpoint la pone en el <c>ETag</c>; el cuerpo
/// (<see cref="ProjectStoryDetailDto.Version"/>) la lleva también porque la SPA no puede leer el <c>ETag</c> por CORS.</summary>
public sealed record ProjectStoryResult(ProjectStoryDetailDto Story, long Version);

/// <summary>
/// El detalle de una historia tal como el panel lo dibuja, compartido por leer, editar, mover y crear: lee la actividad de la historia y hace una sola llamada a
/// <c>FindNamesAsync</c> con el responsable, los actores y los miembros de las asignaciones; los tipos de servicio sólo cuando hay uno que nombrar: el del ítem
/// cotizado o el propio de la historia. El ítem cotizado sale de la foto inmutable del alcance (<see cref="QuotedScope"/>), nunca de la historia: editarla
/// no lo cambia.
/// </summary>
public sealed class ProjectStoryDetailComposer(
    IExecutionContext executionContext,
    IProjectRepository projects,
    IProjectsMemberDirectory members,
    IServiceTypeRepository serviceTypes,
    IProjectStoryTimeProbe timeProbe)
{
    public async Task<ProjectStoryResult> ComposeAsync(
        Guid tenantId,
        Project project,
        ProjectStory story,
        CancellationToken cancellationToken)
    {
        // La actividad es parte del detalle: se lee acá, y en los handlers de escritura el composer se llama después de guardar.
        var activity = await projects.ListActivityAsync(tenantId, story.Id, cancellationToken);
        var memberIds = activity
            .SelectMany(row => new[] { row.ActorMemberId, row.FromMemberId, row.ToMemberId })
            .Append(story.AssigneeMemberId)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        var names = await members.FindNamesAsync(tenantId, memberIds, cancellationToken);

        string? NameOf(Guid? id) => id is { } value ? names.GetValueOrDefault(value) ?? ProjectBoardComposer.NoName : null;

        // Un movimiento muestra columnas, una asignación muestra nombres; creada y editada no tienen origen ni destino.
        (string? From, string? To) Transition(ProjectStoryActivity row) => row.Kind switch
        {
            StoryActivityKind.Moved => (row.FromColumn?.ToString(), row.ToColumn?.ToString()),
            StoryActivityKind.Assigned => (NameOf(row.FromMemberId), NameOf(row.ToMemberId)),
            _ => (null, null),
        };

        async Task<string?> ServiceTypeNameAsync(Guid typeId) =>
            (await serviceTypes.ListAsync(tenantId, cancellationToken)).FirstOrDefault(type => type.Id == typeId)?.Name;

        var located = story.SourceItemId is { } itemId ? project.QuotedScope?.Locate(itemId) : null;
        StoryQuotedItemDto? quotedItem = null;
        if (located is { } found)
        {
            var serviceTypeName = found.Item.ServiceTypeId is { } typeId ? await ServiceTypeNameAsync(typeId) : null;
            quotedItem = new StoryQuotedItemDto(found.Item.Text, found.Item.Detail, found.Phase?.Name, serviceTypeName);
        }

        // El tipo de servicio de la historia, salvo que ya venga en el ítem cotizado (ahí sigue, sin duplicarlo). Una cotizada cuyo ítem no
        // lo traía lo muestra aquí una vez completado (tarjeta 643); quotedItem es la foto del alcance aprobado y no cambia.
        Guid? ownServiceTypeId = located?.Item.ServiceTypeId is null ? story.ServiceTypeId : null;
        var ownServiceTypeName = ownServiceTypeId is { } ownTypeId ? await ServiceTypeNameAsync(ownTypeId) : null;

        var actions = await ProjectBoardActions.ForStoryAsync(
            executionContext, project.Status, () => CanDeleteAsync(tenantId, project, story, cancellationToken));

        var detail = new ProjectStoryDetailDto(
            story.Id,
            story.Key,
            story.Title,
            story.Description,
            story.Column.ToString(),
            story.EpicId,
            story.AssigneeMemberId,
            story.AssigneeMemberId is { } assignee ? names.GetValueOrDefault(assignee) : null,
            story.StartDate,
            story.DueDate,
            story.OutOfScope,
            ownServiceTypeId,
            ownServiceTypeName,
            quotedItem,
            story.Criteria.Select(criterion => new AcceptanceCriterionDto(criterion.Id, criterion.Text, criterion.Done)).ToList(),
            activity
                .Select(row =>
                {
                    var (from, to) = Transition(row);
                    return new StoryActivityDto(
                        row.OccurredAt, NameOf(row.ActorMemberId) ?? ProjectBoardComposer.NoName, row.Kind.ToString(), from, to);
                })
                .ToList(),
            actions.Allowed,
            actions.Paused,
            project.Version);
        return new ProjectStoryResult(detail, project.Version);
    }

    /// <summary>Borrar se ofrece con <c>projects.manage</c>, si el alcance lo permite y si no tiene tiempo; el puerto de tiempo sólo se
    /// consulta cuando las condiciones anteriores se cumplen. El estado del proyecto lo decide
    /// <see cref="ProjectBoardActions.ForStoryAsync"/>, que llama esto una vez por detalle.</summary>
    private async Task<bool> CanDeleteAsync(Guid tenantId, Project project, ProjectStory story, CancellationToken cancellationToken) =>
        executionContext.HasPermission(ProjectsPermissions.Manage)
        && project.CanRemoveStory(story)
        && !await timeProbe.HasTimeAsync(tenantId, story.Id, cancellationToken);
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

        var (project, story) = await ProjectStoryLoader.LoadAsync(
            projects, query.TenantId, query.ProjectId, query.StoryId, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, project, story, cancellationToken);
    }
}

public sealed record UpdateProjectStoryCommand(
    Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, UpdateProjectStoryRequest Request) : ICommand<ProjectStoryResult>;

/// <summary>
/// Edita una historia (spec 2026-12-19): título, descripción, responsable, épica, fecha y la lista entera de criterios; y, desde la tarjeta 643,
/// el tipo de servicio (sólo completa o cambia). El orden es el del contrato: validador, membresía de quien llama, proyecto 404, historia 404,
/// versión 412, 422 <c>paused</c>, responsable elegible (sólo si cambia: quien perdió el permiso no bloquea corregir la descripción; quitarlo
/// siempre se puede), 422 <c>from_quoted_scope</c> si la historia es del alcance cotizado y ya tiene otro tipo, 422 <c>service_type_not_found</c>
/// (sólo si el tipo cambia) y el agregado, que valida la épica y deja la
/// actividad. Un guardado sin cambios no sube la versión, ni audita, ni guarda. La auditoría se publica por
/// <see cref="IProjectsAuditPublisher"/> y la actividad la guarda la unidad de trabajo, las dos en el mismo <c>SaveChanges</c>.
/// </summary>
public sealed class UpdateProjectStoryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsMemberDirectory members,
    IServiceTypeRepository serviceTypes,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<UpdateProjectStoryRequest> validator,
    ProjectsCaller caller,
    ProjectStoryDetailComposer composer)
    : ICommandHandler<UpdateProjectStoryCommand, ProjectStoryResult>
{
    public async Task<ProjectStoryResult> HandleAsync(UpdateProjectStoryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Work, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadForWriteAsync(
            projects, command.TenantId, command.ProjectId, command.StoryId, command.ExpectedVersion, cancellationToken);

        var request = command.Request;
        if (request.AssigneeMemberId is { } assigneeId
            && assigneeId != story.AssigneeMemberId
            && !await members.IsEligibleAsync(command.TenantId, assigneeId, cancellationToken))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryAssigneeNotEligible,
                "The assignee must be an active member who can work on projects.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["AssigneeMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."],
                });
        }

        // El alcance cotizado se anticipa antes de buscar el tipo: una historia cotizada que ya lo tiene responde from_quoted_scope aunque el
        // id enviado no exista. El tipo sólo se busca si cambia: uno ya guardado y después archivado no impide guardar el resto.
        project.EnsureStoryAcceptsServiceType(story.Id, request.ServiceTypeId);
        if (request.ServiceTypeId is { } serviceTypeId && serviceTypeId != story.ServiceTypeId)
        {
            await ProjectStoryServiceTypes.EnsureUsableAsync(serviceTypes, command.TenantId, serviceTypeId, cancellationToken);
        }

        // El validador ya garantizó que título, lista y textos de criterio no son nulos, y que startDate se lee.
        var startDate = ProjectStoryStartDateChoice.Read(request.StartDate);
        var edit = new StoryEdit(
            request.Title!,
            request.Description,
            request.EpicId,
            startDate.Keeps ? story.StartDate : startDate.Date,
            request.DueDate,
            request.Criteria!.Select(criterion => new AcceptanceCriterionInput(criterion!.Id, criterion.Text!, criterion.Done)).ToList(),
            request.ServiceTypeId);
        var now = clock.UtcNow;
        var changed = project.EditStory(story.Id, request.AssigneeMemberId, edit, actorMemberId, now);
        if (changed.Count > 0)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.StoryUpdated,
                ProjectsAuditActions.Resources.Story,
                story.Id.ToString(),
                "success",
                ProjectStoryEditFields.ContractNames(changed),
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, story, cancellationToken);
    }
}

public sealed record MoveProjectStoryCommand(
    Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, MoveProjectStoryRequest Request) : ICommand<ProjectStoryResult>;

/// <summary>
/// Mueve una historia a cualquier columna, también hacia atrás (spec 2026-12-19, P13). El mismo orden que la edición: validador,
/// membresía, proyecto 404, historia 404, versión 412, 422 <c>paused</c> y, al final, 422 <c>advance_unpaid</c> en <c>column</c> si la entrada es a
/// «En progreso» y el proyecto espera el anticipo (tarjeta 638; <see cref="ProjectAdvanceReader"/>). Mover a la columna en que ya está no sube la versión, ni audita, ni guarda. El
/// avance del proyecto (<c>storiesDone</c>) se cuenta en SQL al leer: no hay contador que mantener.
/// </summary>
public sealed class MoveProjectStoryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<MoveProjectStoryRequest> validator,
    ProjectsCaller caller,
    ProjectStoryDetailComposer composer,
    ProjectAdvanceReader advances)
    : ICommandHandler<MoveProjectStoryCommand, ProjectStoryResult>
{
    private static readonly string[] ChangedFields = ["column"];

    public async Task<ProjectStoryResult> HandleAsync(MoveProjectStoryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Work, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var actorMemberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadForWriteAsync(
            projects, command.TenantId, command.ProjectId, command.StoryId, command.ExpectedVersion, cancellationToken);

        // El validador ya garantizó que es un nombre de columna.
        if (!MoveProjectStoryColumn.TryParse(command.Request.Column, out var column))
        {
            throw new InvalidOperationException("The validator accepted a column that is not a StoryColumn name.");
        }

        // El anticipo sólo se lee al entrar a «En progreso» desde otra columna: las demás no lo consultan. La regla la aplica el agregado.
        var advancePending = column == StoryColumn.InProgress
            && story.Column != column
            && await advances.FindPendingAsync(command.TenantId, project, cancellationToken) is not null;

        var now = clock.UtcNow;
        if (project.MoveStory(story.Id, column, advancePending, actorMemberId, now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.StoryMoved,
                ProjectsAuditActions.Resources.Story,
                story.Id.ToString(),
                "success",
                ChangedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, story, cancellationToken);
    }
}

/// <summary>Los nombres de los campos de una historia en el contrato HTTP y en la auditoría (<c>changed_fields</c>): el dominio sólo
/// conoce <see cref="StoryEditField"/> y esta traducción vive en Application. Conserva el orden recibido.</summary>
internal static class ProjectStoryEditFields
{
    public static IReadOnlyCollection<string> ContractNames(IReadOnlyList<StoryEditField> fields) =>
        fields.Select(field => field switch
        {
            StoryEditField.Title => "title",
            StoryEditField.Description => "description",
            StoryEditField.Assignee => "assigneeMemberId",
            StoryEditField.Epic => "epicId",
            StoryEditField.StartDate => "startDate",
            StoryEditField.DueDate => "dueDate",
            StoryEditField.Criteria => "criteria",
            StoryEditField.ServiceType => "serviceTypeId",
            _ => throw new ArgumentOutOfRangeException(nameof(fields), field, "The field has no contract name."),
        }).ToList();
}

/// <summary>La versión que el cliente leyó (412) y, después, que el proyecto admita trabajo (409 <c>projects.project.finished</c> o 422
/// <c>projects.project.paused</c>): el orden de toda escritura del tablero. La regla vive en el agregado (<see cref="Project.EnsureWritable()"/>, que
/// cada método de escritura llama primero); acá sólo se anticipa para que salga antes de las reglas propias de cada handler, y el terminado como
/// 409 (<see cref="ProjectConflicts"/>).</summary>
internal static class ProjectBoardWriteGate
{
    public static void Ensure(Project project, long expectedVersion)
    {
        ProjectVersions.Ensure(project, expectedVersion);
        ProjectConflicts.EnsureWritable(project.Status);
    }
}

/// <summary>La versión que el cliente leyó tiene que ser la del proyecto: si no, 412 <c>concurrency.conflict</c> sin tocar nada (precedente
/// <c>UpdateLoanHandler</c>). La carrera entre dos escrituras la cierra el token de concurrencia de <c>projects.version</c>.</summary>
internal static class ProjectVersions
{
    public static void Ensure(Project project, long expected)
    {
        if (project.Version != expected)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The project changed after it was loaded.");
        }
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
        RuleFor(request => request.Title).StoryTitle();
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
        RuleFor(request => request.ServiceTypeId)
            .NotEqual(Guid.Empty)
            .When(request => request.ServiceTypeId is not null);
        // Contra el dueDate de la petición; contra el inicio ya guardado lo comprueba el agregado, con el mismo texto.
        RuleFor(request => request.StartDate)
            .Cascade(CascadeMode.Stop)
            .Must(value => ProjectStoryStartDateChoice.TryRead(value, out _))
            .WithMessage("Escribe la fecha de inicio como AAAA-MM-DD.")
            .Must((request, value) => !ProjectStory.StartsAfterDue(ProjectStoryStartDateChoice.Read(value).Date, request.DueDate))
            .WithMessage(ProjectStory.StartAfterDueMessage);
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

/// <summary>La regla de título de una historia, una sola para editarla y crearla: obligatorio y de hasta
/// <see cref="ProjectStory.TitleMaxLength"/> caracteres recortado, con los mismos mensajes.</summary>
internal static class ProjectStoryRules
{
    public static IRuleBuilderOptions<T, string?> StoryTitle<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .NotEmpty().WithMessage("Escribe el título de la historia.")
            .Must(title => title is null || title.Trim().Length <= ProjectStory.TitleMaxLength)
            .WithMessage($"El título admite hasta {ProjectStory.TitleMaxLength} caracteres.");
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
