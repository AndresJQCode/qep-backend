using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary><c>Paused</c> lo escriben <see cref="Project.Pause"/> y <see cref="Project.Resume"/>; con <c>Paused</c> el agregado rechaza toda escritura del tablero (<see cref="Project.EnsureWritable()"/>).</summary>
public enum ProjectStatus
{
    Active,
    Paused,

    /// <summary>Cerrado: el trabajo se terminó (<see cref="Project.Close"/>).</summary>
    Closed,

    /// <summary>Cancelado: no se va a terminar (<see cref="Project.Cancel"/>).</summary>
    Cancelled,
}

/// <summary>Los campos del proyecto que cambia <see cref="Project.Update"/>. El orden es el del contrato.</summary>
public enum ProjectEditField
{
    Name,
    ResponsibleMember,
}

/// <summary>La cotización de la que nace un proyecto, con la foto del cliente al momento de crearlo.</summary>
public sealed record ProjectQuotationOrigin(Guid QuotationId, string QuotationNumber, Guid CustomerId, string CustomerName);

/// <summary>Una historia a la que un guardado del cronograma le cambió fechas, y cuáles (<see cref="Project.RescheduleStories"/>).</summary>
public sealed record StoryScheduleEdit(Guid StoryId, IReadOnlyList<StoryEditField> Fields);

/// <summary>
/// Proyecto (<c>Project</c>): trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada, o uno en blanco (sin cotización detrás, con el cliente
/// obligatorio). Guarda una foto inmutable del alcance (<see cref="QuotedScope"/>), una épica por fase incluida y una historia por ítem; una fase opcional
/// que el cliente no aceptó puede agregarse después (<see cref="AddOptionalPhase"/>). El nombre y el responsable se cambian con
/// <see cref="Update"/>. Se pausa y se reanuda (<see cref="Pause"/>, <see cref="Resume"/>): pausado,
/// el tablero no admite escrituras (<see cref="EnsureWritable()"/>). Crea el cronómetro y los registros de tiempo
/// (<see cref="StartTimer"/>, <see cref="LogTime"/>, <see cref="EditTimeEntry"/>, <see cref="RemoveTimeEntry"/>) pero no los guarda ni sube su versión:
/// viven fuera del agregado. El nombre del cliente es una
/// foto (<see cref="SnapshotText.Fit"/>, como <c>ServiceVariantSnapshot</c>): la lista lo muestra y lo busca sin cruzar a Customers.
/// </summary>
public sealed class Project
{
    public const int NameMaxLength = 200;

    public const int CustomerNameMaxLength = 200;

    public const int ClosingNoteMaxLength = 2000;

    public const int CancelReasonMaxLength = 2000;

    private readonly List<ProjectStatusChange> _pendingStatusChanges = [];

    private readonly List<ProjectEpic> _epics = [];

    private readonly List<ProjectStory> _stories = [];

    private readonly List<ProjectStoryActivity> _pendingActivity = [];

    private readonly List<Guid> _removedStoryIds = [];

    private Project()
    {
        Name = string.Empty;
        CustomerName = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    public ProjectStatus Status { get; private set; }

    public Guid CustomerId { get; private set; }

    public string CustomerName { get; private set; }

    public Guid? QuotationId { get; private set; }

    public string? QuotationNumber { get; private set; }

    public Guid ResponsibleMemberId { get; private set; }

    /// <summary>La foto del alcance aprobado; <c>null</c> en un proyecto sin cotización.</summary>
    public QuotedScope? QuotedScope { get; private set; }

    /// <summary>El número más alto que el proyecto entregó alguna vez a una historia; nunca baja, así que una clave <c>HU-n</c> borrada
    /// no se reutiliza. Lo escribe el agregado; un pod viejo que no conoce la columna la deja en 0 y <see cref="NextStoryNumber"/> lo cubre.</summary>
    public int LastStoryNumber { get; private set; }

    /// <summary>Cuándo se pausó el proyecto; <c>null</c> en <c>Active</c>.</summary>
    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>La membresía que pausó; <c>null</c> en <c>Active</c> y también si quien pausó no tiene membresía activa o pausó el sistema.</summary>
    public Guid? PausedByMemberId { get; private set; }

    /// <summary>Los estados en que el proyecto sigue vivo.</summary>
    public static IReadOnlyList<ProjectStatus> LiveStatuses { get; } = [ProjectStatus.Active, ProjectStatus.Paused];

    /// <summary>Los estados finales: «terminado» es los dos juntos.</summary>
    public static IReadOnlyList<ProjectStatus> FinishedStatuses { get; } = [ProjectStatus.Closed, ProjectStatus.Cancelled];

    /// <summary>La fecha de cierre; <c>null</c> salvo en <c>Closed</c>.</summary>
    public DateOnly? ClosedOn { get; private set; }

    public string? ClosingNote { get; private set; }

    /// <summary>Cuándo se canceló; <c>null</c> salvo en <c>Cancelled</c>.</summary>
    public DateTimeOffset? CancelledAt { get; private set; }

    public string? CancelReason { get; private set; }

    public bool IsFinished => IsFinishedStatus(Status);

    public static bool IsFinishedStatus(ProjectStatus status) => FinishedStatuses.Contains(status);

    /// <summary>Si en este estado nacen cobros solos (hitos por fecha y corte mensual): todos menos un cancelado.</summary>
    public static bool IsChargedAutomatically(ProjectStatus status) => status != ProjectStatus.Cancelled;

    /// <summary>Cuándo se fijó la línea base; <c>null</c> sin ella.</summary>
    public DateTimeOffset? BaselineSetAt { get; private set; }

    /// <summary>La membresía que fijó la línea base.</summary>
    public Guid? BaselineSetByMemberId { get; private set; }

    /// <summary>El último día de las historias al fijar la línea base. Se guarda y no se deduce: si se borra la última, lo acordado no puede
    /// moverse.</summary>
    public DateOnly? BaselineEndsOn { get; private set; }

    /// <summary>La línea base vigente; <c>null</c> si nunca se fijó.</summary>
    public ScheduleBaseline? ScheduleBaseline =>
        BaselineSetAt is { } setAt && BaselineSetByMemberId is { } setBy && BaselineEndsOn is { } endsOn
            ? new ScheduleBaseline(setAt, setBy, endsOn)
            : null;

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<ProjectEpic> Epics => _epics;

    public IReadOnlyList<ProjectStory> Stories => _stories;

    /// <summary>Las fases opcionales de la foto que todavía no están en el proyecto, en el orden del alcance; vacía en un proyecto en
    /// blanco. El predicado vive en <see cref="QuotedPhase.IsPendingOptional"/>, el mismo que usa <see cref="AddOptionalPhase"/> (vía
    /// <see cref="QuotedScope.WithOptionalPhaseAccepted"/>): una sola fuente para el tablero y para la regla.</summary>
    public IReadOnlyList<QuotedPhase> AvailableOptionalPhases => QuotedScope?.ExcludedOptionalPhases ?? [];

    public int OutOfScopeCount => Stories.Count(story => story.OutOfScope);

    /// <summary>Las historias en la columna Hecha. Es la misma regla que cuenta la lista de proyectos.</summary>
    public int StoriesDone => Stories.Count(story => story.Column == StoryColumn.Done);

    /// <summary>Las que no están hechas, también las de fuera del alcance: con alguna, el proyecto no se cierra.</summary>
    public int StoriesOpen => Stories.Count - StoriesDone;

    /// <summary>Las horas cotizadas de la historia, en minutos: todos los roles del ítem del que nació, leído de la foto del alcance. Un ítem
    /// da una sola historia, así que el estimado va entero y no se reparte. <c>null</c> si la historia se agregó en el proyecto o su ítem no
    /// está en la foto. El total del proyecto no se saca sumando historias: cada una ya viene redondeada.</summary>
    public int? EstimatedMinutesOf(ProjectStory story)
    {
        ArgumentNullException.ThrowIfNull(story);
        return story.SourceItemId is { } itemId && QuotedScope?.Locate(itemId) is { } location
            ? QuotedEstimate.MinutesOf(location.Item.Estimates)
            : null;
    }

    /// <summary>El consumo de horas del proyecto (tarjeta 790): los minutos de sus historias dentro del alcance contra lo estimado en la
    /// cotización, <c>null</c> en un proyecto en blanco.</summary>
    /// <param name="loggedByStory">Los minutos registrados de cada historia; la que no está suma 0.</param>
    public HoursConsumption HoursOf(IReadOnlyDictionary<Guid, int> loggedByStory) =>
        new(LoggedInScope(Stories, loggedByStory), QuotedScope?.EstimatedMinutes());

    /// <summary>El consumo de una épica: sus historias dentro del alcance <b>de hoy</b> contra las horas de la fase de la que nació; una
    /// épica creada en el proyecto no tiene estimado.</summary>
    public HoursConsumption HoursOf(ProjectEpic epic, IReadOnlyDictionary<Guid, int> loggedByStory)
    {
        ArgumentNullException.ThrowIfNull(epic);
        var phase = epic.SourcePhaseId is { } source ? QuotedScope?.FindPhase(source) : null;
        return new HoursConsumption(
            LoggedInScope(Stories.Where(story => story.EpicId == epic.Id), loggedByStory),
            phase is null ? null : QuotedItem.MinutesOf(phase.Items));
    }

    private static int LoggedInScope(IEnumerable<ProjectStory> stories, IReadOnlyDictionary<Guid, int> loggedByStory) =>
        stories.Where(story => !story.OutOfScope).Sum(story => loggedByStory.GetValueOrDefault(story.Id));

    /// <summary>Una épica por fase de <see cref="QuotedScope.IncludedPhases"/> y una historia por ítem: primero los de cada fase incluida
    /// (en su orden), después los sueltos, sin épica. Los ítems de una fase opcional no aceptada no crean historia.</summary>
    public static Project CreateFromQuotation(
        Guid tenantId,
        string name,
        Guid responsibleMemberId,
        ProjectQuotationOrigin origin,
        QuotedScope scope,
        Guid? actorMemberId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(scope);
        var project = New(
            tenantId, name, responsibleMemberId, origin.CustomerId, origin.CustomerName, origin.QuotationId, origin.QuotationNumber, scope, now);

        var number = 0;
        var position = 0;
        foreach (var phase in scope.IncludedPhases)
        {
            var epic = ProjectEpic.FromPhase(tenantId, project.Id, ++position, phase);
            project._epics.Add(epic);
            foreach (var item in phase.Items)
            {
                project.AppendStory(ProjectStory.FromItem(tenantId, project.Id, epic.Id, ++number, item, now), actorMemberId, now);
            }
        }

        foreach (var item in scope.Items)
        {
            project.AppendStory(ProjectStory.FromItem(tenantId, project.Id, null, ++number, item, now), actorMemberId, now);
        }

        project.LastStoryNumber = number;
        return project;
    }

    /// <summary>Un proyecto en blanco: sin cotización detrás, sin alcance cotizado, épicas ni historias, y con el cliente obligatorio. El
    /// nombre del cliente es una foto, como en <see cref="CreateFromQuotation"/>. Un <see cref="Guid.Empty"/> de cliente es la red del
    /// dominio: el 422 con código lo da antes el handler.</summary>
    public static Project CreateBlank(
        Guid tenantId,
        string name,
        Guid responsibleMemberId,
        Guid customerId,
        string customerName,
        DateTimeOffset now)
    {
        if (customerId == Guid.Empty)
        {
            throw new ArgumentException("A blank project needs a customer.", nameof(customerId));
        }

        return New(tenantId, name, responsibleMemberId, customerId, customerName, null, null, null, now);
    }

    // Lo que las dos altas comparten: normalización del nombre, foto del cliente, estado inicial y versión. Sólo el origen cotizado cambia.
    private static Project New(
        Guid tenantId,
        string name,
        Guid responsibleMemberId,
        Guid customerId,
        string customerName,
        Guid? quotationId,
        string? quotationNumber,
        QuotedScope? scope,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = NormalizeName(name),
            Status = ProjectStatus.Active,
            CustomerId = customerId,
            CustomerName = SnapshotText.Fit(customerName, CustomerNameMaxLength),
            QuotationId = quotationId,
            QuotationNumber = quotationNumber,
            ResponsibleMemberId = responsibleMemberId,
            QuotedScope = scope,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

    /// <summary>La actividad que el agregado dejó pendiente, una sola vez: la unidad de trabajo la guarda en el mismo <c>SaveChanges</c> que
    /// el cambio (calco de <c>Deal.PullHistory</c>).</summary>
    public IReadOnlyList<ProjectStoryActivity> PullActivity()
    {
        var pending = _pendingActivity.ToArray();
        _pendingActivity.Clear();
        return pending;
    }

    /// <summary>Mueve la historia a cualquier columna, también hacia atrás. Devuelve si cambió: mover a la misma columna no sube la versión
    /// ni deja fila. Con el anticipo pendiente (<paramref name="advancePending"/>, que responde Application, como <see cref="RemoveStory"/> con
    /// <c>hasTime</c>) la entrada a <c>InProgress</c> es 422 <c>advance_unpaid</c> en <c>Column</c>, desde cualquier columna; las demás columnas
    /// siguen libres y una historia que ya está en <c>InProgress</c> se queda ahí. Falla antes de tocar nada. La historia tiene que ser del
    /// agregado (el handler ya respondió 404).</summary>
    public bool MoveStory(Guid storyId, StoryColumn column, bool advancePending, Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        var story = RequireStory(storyId);
        var from = story.Column;
        if (advancePending && column == StoryColumn.InProgress && from != column)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.AdvanceUnpaid,
                "The project is waiting for its advance payment.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["Column"] = ["El proyecto espera el anticipo. Márcalo pagado o quita la exigencia en Cobros."],
                });
        }

        if (!story.Move(column, now))
        {
            return false;
        }

        _pendingActivity.Add(ProjectStoryActivity.Moved(story, from, column, actorMemberId, now));
        Touch(now);
        return true;
    }

    /// <summary>Edita la historia y devuelve los campos que cambiaron (vacía si no cambió nada: no sube la versión ni deja fila), en el orden de <see cref="StoryEditField"/>. Un
    /// <c>EpicId</c> que no es de este proyecto, o un tipo de servicio que una historia cotizada no admite, falla antes de tocar nada. Si cambia el responsable deja <c>Assigned</c>; si cambia algo
    /// más, <c>Edited</c>, en ese orden.</summary>
    public IReadOnlyList<StoryEditField> EditStory(
        Guid storyId, Guid? assigneeMemberId, StoryEdit edit, Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(edit);
        var story = RequireStory(storyId);
        if (edit.EpicId is { } epicId && _epics.All(epic => epic.Id != epicId))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryEpicNotFound,
                "The epic does not belong to this project.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["EpicId"] = ["Esa épica ya no está en el proyecto."] });
        }

        if (edit.EpicId != story.EpicId)
        {
            EnsureEpicAcceptsStory(edit.EpicId, story.OutOfScope, story);
        }

        EnsureStoryAcceptsServiceType(storyId, edit.ServiceTypeId);
        var previousAssignee = story.AssigneeMemberId;
        var changed = story.Edit(edit, now);
        var assigneeChanged = story.Assign(assigneeMemberId, now);
        if (assigneeChanged)
        {
            changed.Add(StoryEditField.Assignee);
            _pendingActivity.Add(ProjectStoryActivity.Assigned(story, previousAssignee, assigneeMemberId, actorMemberId, now));
        }

        if (changed.Any(field => field != StoryEditField.Assignee))
        {
            _pendingActivity.Add(ProjectStoryActivity.Edited(story, actorMemberId, now));
        }

        if (changed.Count > 0)
        {
            Touch(now);
        }

        // El orden es el del enum, que es el del contrato.
        changed.Sort();
        return changed;
    }

    /// <summary>Guarda las fechas de varias historias del cronograma, todo o nada (tarjeta 784): revisa todas las filas antes de tocar alguna y junta los
    /// errores (<c>Changes</c> si una historia se repite, <c>Changes[i].StoryId</c> si no es de este proyecto, <c>Changes[i].StartDate</c> si el inicio es
    /// posterior al fin). Cada historia que cambió deja una fila <c>Edited</c>; la versión sube una sola vez, y ninguna si no cambió nada. Devuelve sólo las
    /// que cambiaron, en el orden recibido.</summary>
    public IReadOnlyList<StoryScheduleEdit> RescheduleStories(
        IReadOnlyList<StoryScheduleChange> changes, Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        EnsureScheduleChanges(changes);
        var stories = _stories.ToDictionary(story => story.Id);
        var edits = new List<StoryScheduleEdit>();
        foreach (var change in changes)
        {
            var story = stories[change.StoryId];
            var fields = story.Reschedule(change.StartDate, change.DueDate, now);
            if (fields.Count > 0)
            {
                _pendingActivity.Add(ProjectStoryActivity.Edited(story, actorMemberId, now));
                edits.Add(new StoryScheduleEdit(story.Id, fields));
            }
        }

        if (edits.Count > 0)
        {
            Touch(now);
        }

        return edits;
    }

    /// <summary>La revisión de las filas de un lote de fechas, sin tocar nada: <c>Changes</c> si una historia se repite, <c>Changes[i].StoryId</c> si
    /// no es de este proyecto, <c>Changes[i].StartDate</c> si el inicio es posterior al fin. La comparten <see cref="RescheduleStories"/> y la vista
    /// previa (tarjeta 786), que responde también con el proyecto pausado; por eso no mira la pausa.</summary>
    public void EnsureScheduleChanges(IReadOnlyList<StoryScheduleChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var known = _stories.Select(story => story.Id).ToHashSet();
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var seen = new HashSet<Guid>();
        for (var index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            if (!seen.Add(change.StoryId))
            {
                errors["Changes"] = [ProjectSchedule.RepeatedStoryMessage];
            }

            if (!known.Contains(change.StoryId))
            {
                errors[$"Changes[{index}].StoryId"] = ["Esa historia no está en el proyecto."];
            }

            if (ProjectStory.StartsAfterDue(change.StartDate, change.DueDate))
            {
                errors[$"Changes[{index}].StartDate"] = [ProjectStory.StartAfterDueMessage];
            }
        }

        if (errors.Count > 0)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ValidationFailed, "The schedule changes are not valid.", errors);
        }
    }

    /// <summary>Reemplaza las historias de las que depende una (tarjeta 786). Junta los errores sin tocar nada: <c>DependsOnStoryIds</c> si hay
    /// repetidas, <c>DependsOnStoryIds[i]</c> si no es de este proyecto. Sólo después busca el ciclo, directo o indirecto, que es 422
    /// <c>dependency_cycle</c> en cada índice culpable. Si el conjunto cambió deja una fila <c>Edited</c>, sube la versión y devuelve <c>true</c>; el
    /// orden recibido no cuenta. La historia tiene que ser del agregado.</summary>
    public bool SetStoryDependencies(
        Guid storyId, IReadOnlyList<Guid> dependsOnStoryIds, Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(dependsOnStoryIds);
        var story = RequireStory(storyId);
        var known = _stories.Select(candidate => candidate.Id).ToHashSet();
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (dependsOnStoryIds.Distinct().Count() != dependsOnStoryIds.Count)
        {
            errors["DependsOnStoryIds"] = [ProjectStory.RepeatedDependencyMessage];
        }

        for (var index = 0; index < dependsOnStoryIds.Count; index++)
        {
            if (!known.Contains(dependsOnStoryIds[index]))
            {
                errors[$"DependsOnStoryIds[{index}]"] = ["Esa historia no está en el proyecto."];
            }
        }

        if (errors.Count > 0)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ValidationFailed, "The dependencies are not valid.", errors);
        }

        // La historia y todas las que dependen de ella.
        var dependents = new StoryDependencyGraph(_stories).WithDependents([storyId]);
        for (var index = 0; index < dependsOnStoryIds.Count; index++)
        {
            if (dependents.Contains(dependsOnStoryIds[index]))
            {
                errors[$"DependsOnStoryIds[{index}]"] = ["Con esta historia se cerraría un ciclo de dependencias."];
            }
        }

        if (errors.Count > 0)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ScheduleDependencyCycle, "The dependencies would close a cycle.", errors);
        }

        if (!story.ReplaceDependencies(dependsOnStoryIds, now))
        {
            return false;
        }

        _pendingActivity.Add(ProjectStoryActivity.Edited(story, actorMemberId, now));
        Touch(now);
        return true;
    }

    /// <summary>Copia las fechas de hoy de todas las historias como línea base y reemplaza la anterior (tarjeta 788). Sin ninguna historia con las
    /// dos fechas es 422 <c>nothing_scheduled</c> y nada cambia. La versión sube una vez; no deja actividad porque ninguna historia cambió.</summary>
    public void SetScheduleBaseline(Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        if (!_stories.Any(story => story.StartDate is not null && story.DueDate is not null))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ScheduleNothingScheduled, "No story has both a start date and a due date.");
        }

        // Todas, también las sin fechas: la que ya no tiene suelta las de la línea base anterior.
        foreach (var story in _stories)
        {
            story.CaptureBaseline();
        }

        BaselineSetAt = now;
        BaselineSetByMemberId = actorMemberId;
        BaselineEndsOn = StoriesEndOn();
        Touch(now);
    }

    /// <summary>La mayor de las fechas de las historias; <c>null</c> sin ninguna. Es el fin que se compara contra la línea base: no cuenta los
    /// hitos de pago.</summary>
    public DateOnly? StoriesEndOn() =>
        ProjectSchedule.RangeOf(_stories.SelectMany(story => new[] { story.StartDate, story.DueDate }))?.EndsOn;

    /// <summary>De cada historia, los ids de las historias cargadas de las que depende, por número. Es la lectura que sirve para mostrarlas:
    /// <see cref="ProjectStory.Dependencies"/> son las filas guardadas, que en una carga con carrera pueden nombrar una historia que no
    /// vino.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> DependsOnByStory()
    {
        var graph = new StoryDependencyGraph(_stories);
        return _stories.ToDictionary(
            story => story.Id,
            story => (IReadOnlyList<Guid>)graph.PreviousOf(story).OrderBy(previous => previous.Number).Select(previous => previous.Id).ToList());
    }

    /// <summary>Una historia del alcance cotizado (con ítem de origen) que ya tiene tipo de servicio no lo cambia: otro distinto es 422
    /// <c>from_quoted_scope</c> en <c>ServiceTypeId</c>. Reenviar el mismo, o no enviar ninguno, no es un cambio; completar el de una que no lo
    /// traía sí se permite, una vez. Una agregada fuera del alcance, o de un proyecto en blanco, sí lo cambia. Application la llama antes de
    /// buscar el tipo (como <see cref="EnsureWritable()"/>) para que una cotizada responda este código y no <c>service_type_not_found</c>;
    /// <see cref="EditStory"/> la repite porque la regla es del agregado.</summary>
    public void EnsureStoryAcceptsServiceType(Guid storyId, Guid? serviceTypeId)
    {
        var story = RequireStory(storyId);
        if (story.SourceItemId is not null
            && story.ServiceTypeId is not null
            && serviceTypeId is { } requested
            && requested != story.ServiceTypeId)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryFromQuotedScope,
                "The service type of a story of the quoted scope cannot be changed.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ServiceTypeId"] = ["El tipo de servicio de una historia cotizada no se cambia."],
                });
        }
    }

    /// <summary>Los ids de las historias que el agregado quitó, una sola vez: la unidad de trabajo borra su actividad en el mismo
    /// <c>SaveChanges</c> (calco de <see cref="PullActivity"/>).</summary>
    public IReadOnlyList<Guid> PullRemovedStoryIds()
    {
        var removed = _removedStoryIds.ToArray();
        _removedStoryIds.Clear();
        return removed;
    }

    /// <summary>Agrega una historia en <c>ToDo</c> con la clave siguiente. En un proyecto con cotización nace fuera del alcance cotizado
    /// y en uno en blanco no lleva marca; en los dos exige el tipo de servicio y lo guarda. Una épica ajena o un tipo faltante fallan antes de tocar nada.</summary>
    public ProjectStory AddStory(string title, Guid? epicId, Guid? serviceTypeId, Guid actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        if (epicId is { } epic && _epics.All(candidate => candidate.Id != epic))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryEpicNotFound,
                "The epic does not belong to this project.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["EpicId"] = ["Esa épica ya no está en el proyecto."] });
        }

        var fromQuotation = QuotationId is not null;
        EnsureEpicAcceptsStory(epicId, fromQuotation, existing: null);
        if (serviceTypeId is null)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryServiceTypeRequired,
                "A story needs a service type.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ServiceTypeId"] = ["Elige el tipo de servicio de la historia."],
                });
        }

        var number = NextStoryNumber();
        var story = ProjectStory.Added(
            TenantId, Id, epicId, number, title, fromQuotation, serviceTypeId, now);
        LastStoryNumber = number;
        AppendStory(story, actorMemberId, now);
        Touch(now);
        return story;
    }

    /// <summary>Quita una historia. En un proyecto con cotización sólo una agregada (<c>OutOfScope</c>); con tiempo registrado, ninguna
    /// (<paramref name="hasTime"/> lo responde el puerto de tiempo). Falla antes de tocar nada; si pasa, el número queda gastado en
    /// <see cref="LastStoryNumber"/>.</summary>
    public void RemoveStory(Guid storyId, bool hasTime, DateTimeOffset now)
    {
        EnsureWritable();
        var story = RequireStory(storyId);
        if (!CanRemoveStory(story))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryFromQuotedScope,
                "A story of the quoted scope cannot be deleted.");
        }

        if (hasTime)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryHasTime,
                "A story with logged time cannot be deleted.");
        }

        LastStoryNumber = NextStoryNumber() - 1;
        _stories.Remove(story);
        // Las que dependían de ella dejan de hacerlo; no es una edición suya, así que no dejan actividad.
        foreach (var other in _stories)
        {
            other.ForgetDependencyOn(story.Id);
        }

        _removedStoryIds.Add(story.Id);
        Touch(now);
    }

    /// <summary>La regla de borrado sin el tiempo: en un proyecto con cotización sólo se quita lo agregado después.</summary>
    public bool CanRemoveStory(ProjectStory story)
    {
        ArgumentNullException.ThrowIfNull(story);
        return QuotationId is null || story.OutOfScope;
    }

    /// <summary>Cambia el nombre y el responsable, y devuelve lo que cambió en el orden de <see cref="ProjectEditField"/> (vacía si nada: no
    /// sube la versión). El nombre se guarda recortado y se compara de forma ordinal. A propósito no llama a <see cref="EnsureWritable()"/>: no
    /// es una escritura del tablero y el contrato la admite con el proyecto pausado. Tampoco deja actividad, que es de las historias, ni toca
    /// historias, horas o cotización. Terminado no se edita (<see cref="EnsureNotFinished()"/>). Que el responsable pueda trabajar en proyectos
    /// lo decide Application.</summary>
    public IReadOnlyList<ProjectEditField> Update(string name, Guid responsibleMemberId, DateTimeOffset now)
    {
        EnsureNotFinished();
        var normalized = NormalizeName(name);
        var changed = new List<ProjectEditField>();
        if (!string.Equals(Name, normalized, StringComparison.Ordinal))
        {
            Name = normalized;
            changed.Add(ProjectEditField.Name);
        }

        if (ResponsibleMemberId != responsibleMemberId)
        {
            ResponsibleMemberId = responsibleMemberId;
            changed.Add(ProjectEditField.ResponsibleMember);
        }

        if (changed.Count > 0)
        {
            Touch(now);
        }

        return changed;
    }

    /// <summary>Pausa el proyecto: congela el tablero hasta <see cref="Resume"/>. Ya pausado es 422 <c>already_paused</c> y no toca nada. La
    /// membresía puede ser <c>null</c> (quien pausó no tiene una activa). Nada pausa solo el proyecto: esperar el anticipo (tarjeta 638) bloquea
    /// la entrada a «En progreso», no pausa.</summary>
    public void Pause(Guid? actorMemberId, DateTimeOffset now)
    {
        EnsureTransition(!IsFinished);
        if (Status == ProjectStatus.Paused)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.AlreadyPaused, "The project is already paused.");
        }

        Status = ProjectStatus.Paused;
        PausedAt = now;
        PausedByMemberId = actorMemberId;
        Touch(now);
    }

    /// <summary>Reanuda el proyecto y borra la pausa vigente (el historial de pausas vive en la auditoría). Sin pausar es 422 <c>not_paused</c>.</summary>
    public void Resume(DateTimeOffset now)
    {
        EnsureTransition(!IsFinished);
        if (Status != ProjectStatus.Paused)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.NotPaused, "The project is not paused.");
        }

        Status = ProjectStatus.Active;
        PausedAt = null;
        PausedByMemberId = null;
        Touch(now);
    }

    /// <summary>Cierra el proyecto. Falla antes de tocar nada, en este orden: terminado (<c>invalid_transition</c>, la red; el 409 lo da antes
    /// Application), alguna historia sin hacer (422 <c>stories_open</c>), un cronómetro corriendo (<paramref name="hasRunningTimer"/> lo
    /// responde Application, 422 <c>timer_running</c>) y fecha posterior a <paramref name="today"/>, la del tenant (422
    /// <c>validation.failed</c> en <c>ClosedOn</c>). Cerrar uno pausado borra la pausa. No deja actividad, que es de las historias.</summary>
    public ProjectStatusChange Close(
        DateOnly closedOn, string? note, Guid? actorMemberId, bool hasRunningTimer, DateOnly today, DateTimeOffset now)
    {
        EnsureTransition(!IsFinished);
        if (StoriesOpen > 0)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.StoriesOpen, $"{StoriesOpen} stories are not done.");
        }

        if (hasRunningTimer)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.TimerRunning, "Someone has a timer running on the project.");
        }

        if (closedOn > today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The closing date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ClosedOn"] = ["La fecha de cierre no puede ser posterior a hoy."],
                });
        }

        var trimmed = note?.Trim();
        ClosedOn = closedOn;
        ClosingNote = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        Finish(ProjectStatus.Closed, ClosingNote, actorMemberId, now);
        return _pendingStatusChanges[^1];
    }

    /// <summary>Cancela el proyecto, con su motivo. Sólo mira la transición: ni las historias ni el tiempo lo frenan. Los cronómetros los
    /// detiene Application.</summary>
    public void Cancel(string reason, Guid? actorMemberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reason);
        EnsureTransition(!IsFinished);
        CancelledAt = now;
        CancelReason = reason.Trim();
        Finish(ProjectStatus.Cancelled, CancelReason, actorMemberId, now);
    }

    /// <summary>Vuelve un proyecto terminado a <c>Active</c> y borra cómo terminó; el historial queda en los
    /// <see cref="ProjectStatusChange"/>.</summary>
    public void Reopen(Guid? actorMemberId, DateTimeOffset now)
    {
        EnsureTransition(IsFinished);
        Status = ProjectStatus.Active;
        ClosedOn = null;
        ClosingNote = null;
        CancelledAt = null;
        CancelReason = null;
        _pendingStatusChanges.Add(ProjectStatusChange.Of(this, null, actorMemberId, now));
        Touch(now);
    }

    /// <summary>Los pasos de estado que el agregado dejó pendientes, una sola vez (calco de <see cref="PullActivity"/>).</summary>
    public IReadOnlyList<ProjectStatusChange> PullStatusChanges()
    {
        var pending = _pendingStatusChanges.ToArray();
        _pendingStatusChanges.Clear();
        return pending;
    }

    private void Finish(ProjectStatus status, string? reason, Guid? actorMemberId, DateTimeOffset now)
    {
        Status = status;
        PausedAt = null;
        PausedByMemberId = null;
        _pendingStatusChanges.Add(ProjectStatusChange.Of(this, reason, actorMemberId, now));
        Touch(now);
    }

    private static void EnsureTransition(bool allowed)
    {
        if (!allowed)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.InvalidTransition, "That step does not apply to the status of the project.");
        }
    }

    /// <summary>Con el proyecto cerrado o cancelado es <c>projects.project.finished</c>: la red del dominio, el 409 lo da antes
    /// Application. Sola la llama <see cref="Update"/>, que en pausa sí se admite.</summary>
    public void EnsureNotFinished() => EnsureNotFinished(Status);

    /// <summary>El guardián de toda escritura del tablero y del tiempo: primero que no esté terminado y después que no esté pausado (422
    /// <c>projects.project.paused</c>), sin mapa de campos. Es la primera línea de cada método que escribe el tablero, antes de cualquier otra
    /// regla y del «no cambió nada», así que ni una escritura sin cambios pasa. Es público porque Application lo anticipa para fijar el orden
    /// de los errores. Lo llaman también <see cref="StartTimer"/>, <see cref="LogTime"/>, <see cref="EditTimeEntry"/> y
    /// <see cref="RemoveTimeEntry"/>; detener el cronómetro no lo llama, porque se permite siempre.</summary>
    public void EnsureWritable() => EnsureWritable(Status);

    /// <summary>La misma comprobación sobre un estado suelto, para el que se relee con la fila retenida.</summary>
    public static void EnsureWritable(ProjectStatus status)
    {
        EnsureNotFinished(status);
        if (status == ProjectStatus.Paused)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ProjectPaused, "The project is paused.");
        }
    }

    private static void EnsureNotFinished(ProjectStatus status)
    {
        if (IsFinishedStatus(status))
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.ProjectFinished, "The project is finished.");
        }
    }

    /// <summary>Arranca el cronómetro de una persona en una historia. Con el proyecto pausado es 422 <c>paused</c>. No toca la versión del
    /// proyecto: el agregado crea el cronómetro y el handler lo guarda. Detener no pasa por aquí (<see cref="StoryTimer.Stop"/>): se permite
    /// con el proyecto pausado. La historia tiene que ser del agregado (el handler ya respondió 404).</summary>
    public StoryTimer StartTimer(Guid storyId, Guid memberId, DateTimeOffset now)
    {
        EnsureWritable();
        var story = RequireStory(storyId);
        return StoryTimer.Start(story, memberId, now);
    }

    /// <summary>Registra a mano el tiempo de una persona en una historia. Con el proyecto pausado es 422 <c>paused</c> (antes que la fecha); una
    /// fecha de <paramref name="values"/> (<see cref="TimeEntryValues"/>) posterior a <paramref name="today"/> (la fecha local del tenant) es 422 <c>future_date</c>. No toca la versión
    /// del proyecto ni deja fila de actividad: el agregado crea el registro y el handler lo guarda. La historia tiene que ser del agregado
    /// (el handler ya respondió 404).</summary>
    public TimeEntry LogTime(
        Guid storyId, Guid memberId, TimeEntryValues values, DateOnly today, DateTimeOffset now)
    {
        EnsureWritable();
        var story = RequireStory(storyId);
        return TimeEntry.Manual(story, memberId, values, today, now);
    }

    /// <summary>Edita un registro y devuelve los campos que cambiaron, en el orden de <see cref="TimeEntryField"/> (vacía si no cambió nada: no
    /// sube la versión del registro). Pausado es 422 <c>paused</c>, antes que todo; un registro cobrado (<paramref name="chargeStatus"/> es el estado del
    /// cobro que lo reclama, <c>null</c> si nadie) es 422 <c>billed</c>, antes que la fecha. El registro tiene que ser de este proyecto.</summary>
    public IReadOnlyList<TimeEntryField> EditTimeEntry(
        TimeEntry entry, TimeEntryValues values, DateOnly today, DateTimeOffset now, ProjectChargeStatus? chargeStatus)
    {
        EnsureWritable();
        RequireEntry(entry);
        EnsureNotBilled(entry, chargeStatus);
        return entry.Edit(values, today, now);
    }

    /// <summary>La regla del borrado de un registro: pausado es 422 <c>paused</c> y uno cobrado, 422 <c>billed</c>. No quita nada por sí mismo: el
    /// handler lo saca del repositorio cuando el guardián deja pasar. El registro tiene que ser de este proyecto.</summary>
    public void RemoveTimeEntry(TimeEntry entry, ProjectChargeStatus? chargeStatus)
    {
        EnsureWritable();
        RequireEntry(entry);
        EnsureNotBilled(entry, chargeStatus);
    }

    /// <summary>Aparta un registro del cobro (<paramref name="billable"/> <c>false</c>) o lo vuelve a poner. Devuelve si cambió algo. Uno cobrado es
    /// 422 <c>billed</c>, aunque pida lo mismo que ya tiene; uno en un borrador se suelta al apartarlo. <b>No pide el proyecto activo</b>: apartar
    /// horas es cobro, no trabajo del tablero, y se hace con el proyecto pausado. No sube la versión del proyecto. El registro tiene que ser de este
    /// proyecto.</summary>
    public bool SetTimeEntryBillable(TimeEntry entry, bool billable, ProjectChargeStatus? chargeStatus, DateTimeOffset now)
    {
        RequireEntry(entry);
        EnsureNotBilled(entry, chargeStatus);
        return entry.SetBillable(billable, now);
    }

    /// <summary>Reclama un registro sin cobrar para un borrador (tarjeta 650): sólo uno facturable y sin cobro vivo (<paramref name="currentClaim"/>
    /// es el estado del cobro que lo reclama, <c>null</c> si nadie). El handler sólo trae esos; pedir otro es un error de quien llama. No sube la
    /// versión del proyecto, sí la del registro. No pide el proyecto activo: cobrar no es trabajo del tablero.</summary>
    public void ClaimTimeEntry(TimeEntry entry, Guid chargeId, ProjectChargeStatus? currentClaim, DateTimeOffset now)
    {
        RequireEntry(entry);
        if (TimeEntryBilling.StateOf(entry.Billable, currentClaim) != TimeEntryState.Unbilled)
        {
            throw new InvalidOperationException($"Time entry {entry.Id} cannot be claimed.");
        }

        entry.Claim(chargeId, now);
    }

    /// <summary>Sostiene en el cobro un registro que ese cobro ya reclama (tarjeta 651): sube la versión del registro y no lo suelta, así una
    /// edición en vuelo y la confirmación no ganan las dos. El registro tiene que ser de este proyecto y de ese cobro. No sube la versión del
    /// proyecto ni pide el proyecto activo.</summary>
    public void HoldTimeEntry(TimeEntry entry, Guid chargeId, DateTimeOffset now)
    {
        RequireEntryOfCharge(entry, chargeId);
        entry.Hold(now);
    }

    /// <summary>Suelta del cobro un registro que ese cobro reclama (tarjeta 651): queda sin cobro, facturable como estaba, y sube su versión. Las
    /// mismas condiciones que <see cref="HoldTimeEntry"/>.</summary>
    public void ReleaseTimeEntry(TimeEntry entry, Guid chargeId, DateTimeOffset now)
    {
        RequireEntryOfCharge(entry, chargeId);
        entry.Release(now);
    }

    private void RequireEntryOfCharge(TimeEntry entry, Guid chargeId)
    {
        RequireEntry(entry);
        if (entry.ChargeId != chargeId)
        {
            throw new InvalidOperationException($"Time entry {entry.Id} does not belong to charge {chargeId}.");
        }
    }

    /// <summary>Crea una épica al final del orden, sin fase de origen.</summary>
    public ProjectEpic AddEpic(string name, DateTimeOffset now)
    {
        EnsureWritable();
        var epic = ProjectEpic.Create(TenantId, Id, NextEpicPosition(), name);
        _epics.Add(epic);
        Touch(now);
        return epic;
    }

    /// <summary>Agrega al proyecto una fase opcional que el cliente no aceptó al aprobar: su épica al final y una historia por ítem en
    /// <c>ToDo</c>, dentro del alcance cotizado (sin la marca de fuera del alcance), con las claves siguientes. La foto la reemplaza una
    /// instancia en la que esa fase pasa a aceptada y la versión sube una sola vez. Una fase que no existe en la foto (también en un proyecto en
    /// blanco) o que no es opcional es 422 <c>phase_not_optional</c>; una ya aceptada es la red del agregado (el 409 lo da antes el handler).
    /// Falla antes de tocar nada.</summary>
    public ProjectEpic AddOptionalPhase(Guid phaseId, Guid? actorMemberId, DateTimeOffset now)
    {
        EnsureWritable();
        var phase = QuotedScope?.FindPhase(phaseId);
        if (phase is null || !phase.Optional)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.PhaseNotOptional,
                "The phase does not exist in the quotation or is not optional.");
        }

        if (phase.IsAddedOptional)
        {
            throw new InvalidOperationException($"Phase {phaseId} is already in project {Id}.");
        }

        var epic = ProjectEpic.FromPhase(TenantId, Id, NextEpicPosition(), phase);
        _epics.Add(epic);
        var number = NextStoryNumber();
        foreach (var item in phase.Items)
        {
            AppendStory(ProjectStory.FromItem(TenantId, Id, epic.Id, number++, item, now), actorMemberId, now);
        }

        LastStoryNumber = NextStoryNumber() - 1;
        QuotedScope = QuotedScope!.WithOptionalPhaseAccepted(phase.Id);
        Touch(now);
        return epic;
    }

    /// <summary>Renombra una épica y devuelve si cambió: el mismo nombre (recortado) no sube la versión. La épica tiene que ser del
    /// agregado (el handler ya respondió 404).</summary>
    public bool RenameEpic(Guid epicId, string name, DateTimeOffset now)
    {
        EnsureWritable();
        var epic = RequireEpic(epicId);
        if (!epic.Rename(name))
        {
            return false;
        }

        Touch(now);
        return true;
    }

    /// <summary>Una épica se puede entregar si no está entregada ya, hay al menos una historia que cuente y todas están hechas. Cuentan, dentro
    /// del alcance, las que están en ella y las que nacieron en su fase estén donde estén (tarjeta 832): mover una historia cotizada no cobra el
    /// hito con trabajo pendiente. Si no cuenta ninguna: una fase de la cotización (con <c>SourcePhaseId</c>, también una opcional agregada) no
    /// se entrega, porque entregarla cobra su hito sin nada de lo cotizado; una épica creada en el proyecto cuenta todas las suyas.</summary>
    public bool CanDeliverEpic(ProjectEpic epic)
    {
        ArgumentNullException.ThrowIfNull(epic);
        return !epic.IsDelivered && StoriesBlockingDelivery(epic) is null;
    }

    /// <summary>Registra la entrega de la fase. Falla antes de tocar nada, en este orden: pausado, ya entregada (la red del agregado, el 409 lo
    /// da antes el handler), historias abiertas (422 <c>stories_open</c>) y fecha posterior a <paramref name="today"/>, la del tenant (422
    /// <c>validation.failed</c> en <c>AcceptedOn</c>). No deja actividad, que es de las historias.</summary>
    public void DeliverEpic(
        Guid epicId, DateOnly acceptedOn, string acceptedByName, string? note, Guid? actorMemberId, DateOnly today, DateTimeOffset now)
    {
        EnsureWritable();
        var epic = RequireEpic(epicId);
        if (epic.IsDelivered)
        {
            throw new InvalidOperationException($"Epic {epicId} is already delivered.");
        }

        if (StoriesBlockingDelivery(epic) is { } blocker)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.EpicStoriesOpen, blocker);
        }

        if (acceptedOn > today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The acceptance date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["AcceptedOn"] = ["La fecha de la entrega no puede ser posterior a hoy."],
                });
        }

        var trimmedNote = note?.Trim();
        epic.Deliver(new PhaseDelivery(
            acceptedOn,
            acceptedByName.Trim(),
            string.IsNullOrEmpty(trimmedNote) ? null : trimmedNote,
            actorMemberId,
            now));
        Touch(now);
    }

    /// <summary>Borra la entrega de la fase y devuelve si había una: sin entrega no toca nada. Los cobros no son del agregado.</summary>
    public bool RevertEpicDelivery(Guid epicId, DateTimeOffset now)
    {
        EnsureWritable();
        var epic = RequireEpic(epicId);
        if (!epic.IsDelivered)
        {
            return false;
        }

        epic.RevertDelivery();
        Touch(now);
        return true;
    }

    // La única regla de entrada a una fase entregada: una historia dentro del alcance no entra, porque sería trabajo que el cliente no aceptó.
    // Vuelve la que nació en esa fase y está hecha (tarjeta 832), con la columna guardada; una de fuera del alcance entra siempre (en un proyecto
    // cotizado toda historia agregada lo es). <paramref name="existing"/> es null en una historia nueva.
    private void EnsureEpicAcceptsStory(Guid? epicId, bool outOfScope, ProjectStory? existing)
    {
        if (outOfScope || epicId is not { } id)
        {
            return;
        }

        var epic = RequireEpic(id);
        if (!epic.IsDelivered)
        {
            return;
        }

        var bornHere = existing is not null && IsBornIn(existing, epic);
        if (bornHere && existing!.Column == StoryColumn.Done)
        {
            return;
        }

        var message = bornHere
            ? "Esa fase ya se entregó. Termina la historia antes de devolverla."
            : "Esa fase ya se entregó.";
        throw new ProjectsDomainException(
            ProjectsErrorCodes.EpicAlreadyDelivered,
            "The epic is already delivered.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["EpicId"] = [message] });
    }

    // Nació en la fase de la épica: su ítem de origen está en esa fase de la foto. Falsa en una épica creada en el proyecto y en un proyecto en
    // blanco.
    private bool IsBornIn(ProjectStory story, ProjectEpic epic) =>
        epic.SourcePhaseId is { } source
        && story.SourceItemId is { } itemId
        && QuotedScope?.Locate(itemId)?.Phase?.Id == source;

    // Las que cuentan para entregarla. La única definición: de aquí salen CanDeliverEpic, el 422 y OpenStoriesOfDelivery.
    private List<ProjectStory> StoriesOfDelivery(ProjectEpic epic)
    {
        var counted = _stories.Where(story => !story.OutOfScope && (story.EpicId == epic.Id || IsBornIn(story, epic))).ToList();
        return counted.Count == 0 && epic.SourcePhaseId is null
            ? _stories.Where(story => story.EpicId == epic.Id).ToList()
            : counted;
    }

    /// <summary>Las historias que cuentan para entregar la épica y no están hechas, por número; vacía si ya está entregada, si todas las que
    /// cuentan están hechas y también si no cuenta ninguna (una épica sin historias, una fase de la foto sin ítems), que no se entrega. Si se puede
    /// entregar lo dice <see cref="CanDeliverEpic"/>, no la lista vacía.</summary>
    public IReadOnlyList<ProjectStory> OpenStoriesOfDelivery(ProjectEpic epic)
    {
        ArgumentNullException.ThrowIfNull(epic);
        return epic.IsDelivered
            ? []
            : StoriesOfDelivery(epic).Where(story => story.Column != StoryColumn.Done).OrderBy(story => story.Number).ToList();
    }

    // Por qué sus historias no dejan entregar la épica (que no está entregada), o null si la dejan. La regla y el mensaje del 422 salen de aquí.
    private string? StoriesBlockingDelivery(ProjectEpic epic)
    {
        if (StoriesOfDelivery(epic).Count == 0)
        {
            return epic.SourcePhaseId is null
                ? "The epic has no stories to deliver."
                : "The quoted phase has no quoted stories to deliver.";
        }

        var open = OpenStoriesOfDelivery(epic);
        return open.Count == 0
            ? null
            : $"Stories that count for this delivery are not done: {string.Join(", ", open.Select(story => story.Key))}.";
    }

    private ProjectEpic RequireEpic(Guid epicId) =>
        _epics.FirstOrDefault(epic => epic.Id == epicId)
        ?? throw new InvalidOperationException($"Epic {epicId} does not belong to project {Id}.");

    /// <summary>El siguiente número: nunca uno ya entregado ni uno en uso. El <c>Max</c> con las historias cubre al pod viejo que no escribe
    /// la columna durante el despliegue.</summary>
    private int NextStoryNumber() =>
        Math.Max(LastStoryNumber, _stories.Select(story => story.Number).DefaultIfEmpty(0).Max()) + 1;

    private int NextEpicPosition() => _epics.Count == 0 ? 1 : _epics.Max(epic => epic.Position) + 1;

    private void AppendStory(ProjectStory story, Guid? actorMemberId, DateTimeOffset now)
    {
        _stories.Add(story);
        _pendingActivity.Add(ProjectStoryActivity.Created(story, actorMemberId, now));
    }

    private ProjectStory RequireStory(Guid storyId) =>
        _stories.FirstOrDefault(story => story.Id == storyId)
        ?? throw new InvalidOperationException($"Story {storyId} does not belong to project {Id}.");

    private static void EnsureNotBilled(TimeEntry entry, ProjectChargeStatus? chargeStatus)
    {
        if (TimeEntryBilling.StateOf(entry.Billable, chargeStatus) == TimeEntryState.Billed)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.TimeEntryBilled, "The time entry is already billed.");
        }
    }

    private void RequireEntry(TimeEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ProjectId != Id)
        {
            throw new InvalidOperationException($"Time entry {entry.Id} does not belong to project {Id}.");
        }
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"A project name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }
}
