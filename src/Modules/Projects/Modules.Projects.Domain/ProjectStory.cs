using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary>Las columnas del tablero: Por hacer, En progreso, En revisión, Hecho. Viajan por nombre.</summary>
public enum StoryColumn
{
    ToDo,
    InProgress,
    InReview,
    Done,
}

/// <summary>Qué campo de una historia cambió al editarla. El orden de los valores es el del contrato —título, descripción, responsable,
/// épica, fecha de inicio, fecha objetivo, criterios y tipo de servicio— y <c>Project.EditStory</c> devuelve la lista ordenada por él. Cómo se llama cada campo en el contrato HTTP
/// lo decide la capa Application, no el dominio.</summary>
public enum StoryEditField
{
    Title,
    Description,
    Assignee,
    Epic,
    StartDate,
    DueDate,
    Criteria,
    ServiceType,
}

/// <summary>Un criterio como lo manda el <c>PUT</c>: sin <see cref="Id"/> es nuevo; el que no viene se quita.</summary>
public sealed record AcceptanceCriterionInput(Guid? Id, string Text, bool Done);

/// <summary>Lo que el <c>PUT</c> deja editar de una historia, menos el responsable (que va aparte: cambia con su propia fila de actividad).
/// <c>ServiceTypeId</c> en <c>null</c> es «no cambia»: un tipo se completa o se cambia, nunca se quita (tarjeta 643).</summary>
public sealed record StoryEdit(
    string Title,
    string? Description,
    Guid? EpicId,
    DateOnly? StartDate,
    DateOnly? DueDate,
    IReadOnlyList<AcceptanceCriterionInput> Criteria,
    Guid? ServiceTypeId = null);

/// <summary>Historia (<c>ProjectStory</c>): trabajo concreto del tablero, con clave <c>HU-n</c> por proyecto. Nace de un ítem de la
/// cotización o se agrega después. Sólo el agregado <see cref="Project"/> la crea.</summary>
public sealed class ProjectStory
{
    /// <summary>El tope de <c>ProjectPlanLimits.ItemTextMaxLength</c> de Quotations (la historia nace del texto del ítem): Projects no lo ve.</summary>
    public const int TitleMaxLength = 2000;

    public const int DescriptionMaxLength = 4000;

    public const int MaxCriteria = 50;

    /// <summary>El texto del 422 en <c>startDate</c>; lo comparten el agregado y el validador del <c>PUT</c>.</summary>
    public const string StartAfterDueMessage = "La fecha de inicio no puede ser posterior a la fecha objetivo.";

    public const int MaxDependencies = 20;

    /// <summary>El texto del 422 en <c>dependsOnStoryIds</c>; lo comparten el agregado y el validador del <c>PUT</c>.</summary>
    public const string RepeatedDependencyMessage = "Hay historias repetidas en la lista.";

    private readonly List<AcceptanceCriterion> _criteria = [];
    private readonly List<StoryDependency> _dependencies = [];

    private ProjectStory()
    {
        Title = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid? EpicId { get; private set; }

    /// <summary>Desde 1, por proyecto.</summary>
    public int Number { get; private set; }

    /// <summary>La clave <c>HU-n</c> de un número; la usa también el cronómetro, que la lee por proyección sin cargar la historia.</summary>
    public static string KeyOf(int number) => $"HU-{number}";

    public string Key => KeyOf(Number);

    public string Title { get; private set; }

    public StoryColumn Column { get; private set; }

    public Guid? AssigneeMemberId { get; private set; }

    /// <summary>El ítem de la cotización del que nació; <c>null</c> en una historia agregada en el proyecto.</summary>
    public Guid? SourceItemId { get; private set; }

    public Guid? ServiceTypeId { get; private set; }

    public bool OutOfScope { get; private set; }

    public string? Description { get; private set; }

    /// <summary>La fecha de inicio del cronograma (tarjeta 782). Puede ir sola, sin fecha objetivo, y al revés.</summary>
    public DateOnly? StartDate { get; private set; }

    public DateOnly? DueDate { get; private set; }

    /// <summary>La fecha de inicio de la línea base; <c>null</c> si no estaba en ella.</summary>
    public DateOnly? BaselineStartDate { get; private set; }

    /// <summary>La fecha objetivo de la línea base; <c>null</c> si no estaba en ella.</summary>
    public DateOnly? BaselineDueDate { get; private set; }

    /// <summary>Cuántas filas de actividad lleva la historia: la siguiente toma <c>ActivityCount + 1</c> como ordinal. Viaja con la
    /// historia y lo protege la versión del proyecto (calco de <c>Deal.HistoryCount</c>).</summary>
    public int ActivityCount { get; private set; }

    /// <summary>En el orden en que se dibujan (<see cref="AcceptanceCriterion.Position"/>): siempre ordenados aquí, porque la base no
    /// garantiza el orden con que EF los trae.</summary>
    public IReadOnlyList<AcceptanceCriterion> Criteria => _criteria.OrderBy(criterion => criterion.Position).ToList();

    /// <summary>De qué historias depende ésta. Ordenadas por id para que la lista no dependa de cómo las traiga EF.</summary>
    public IReadOnlyList<StoryDependency> Dependencies =>
        _dependencies.OrderBy(dependency => dependency.DependsOnStoryId).ToList();

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Atrasada: la fecha objetivo ya pasó y la historia no está hecha. Vencer hoy no es atraso. <paramref name="today"/> es el día de
    /// la empresa, en su zona.</summary>
    public bool IsOverdue(DateOnly today) => DueDate is { } due && due < today && Column != StoryColumn.Done;

    /// <summary>Hay las dos fechas y el inicio es posterior al fin (empezar y vencer el mismo día vale). Es la única regla: la usan el
    /// validador del <c>PUT</c> y <see cref="Edit"/>, que además ve la fecha que ya estaba guardada.</summary>
    public static bool StartsAfterDue(DateOnly? startDate, DateOnly? dueDate) =>
        startDate is { } start && dueDate is { } due && start > due;

    /// <summary>Pasada de horas: hay estimado y lo registrado es mayor. Igualarlo no cuenta, y una historia hecha también puede estarlo.</summary>
    public static bool IsOverEstimate(int loggedMinutes, int? estimatedMinutes) =>
        estimatedMinutes is { } estimate && loggedMinutes > estimate;

    internal int NextActivityOrdinal() => ++ActivityCount;

    internal bool Move(StoryColumn column, DateTimeOffset now)
    {
        if (Column == column)
        {
            return false;
        }

        Column = column;
        UpdatedAt = now;
        return true;
    }

    internal bool Assign(Guid? memberId, DateTimeOffset now)
    {
        if (AssigneeMemberId == memberId)
        {
            return false;
        }

        AssigneeMemberId = memberId;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Aplica título, descripción, épica, fechas, criterios y tipo de servicio (el responsable va por <see cref="Assign"/>). Devuelve los campos que
    /// cambiaron (sin el responsable, que va por <see cref="Assign"/>); si cambió algo, <c>UpdatedAt</c> toma <paramref name="now"/>. La épica ya viene validada por el agregado.</summary>
    internal List<StoryEditField> Edit(StoryEdit edit, DateTimeOffset now)
    {
        var title = NormalizeTitle(edit.Title);
        var description = NormalizeDescription(edit.Description);
        var changed = new List<StoryEditField>();
        // Antes de tocar los criterios: un par de fechas inválido no deja nada a medias.
        if (StartsAfterDue(edit.StartDate, edit.DueDate))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The story cannot start after its due date.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [nameof(StartDate)] = [StartAfterDueMessage] });
        }

        var criteriaChanged = ReplaceCriteria(edit.Criteria);
        if (Title != title)
        {
            Title = title;
            changed.Add(StoryEditField.Title);
        }

        if (Description != description)
        {
            Description = description;
            changed.Add(StoryEditField.Description);
        }

        if (EpicId != edit.EpicId)
        {
            EpicId = edit.EpicId;
            changed.Add(StoryEditField.Epic);
        }

        SetDates(edit.StartDate, edit.DueDate, changed);

        if (criteriaChanged)
        {
            changed.Add(StoryEditField.Criteria);
        }

        if (edit.ServiceTypeId is { } serviceTypeId && ServiceTypeId != serviceTypeId)
        {
            ServiceTypeId = serviceTypeId;
            changed.Add(StoryEditField.ServiceType);
        }

        if (changed.Count > 0)
        {
            UpdatedAt = now;
        }

        return changed;
    }

    /// <summary>Cambia sólo las fechas (guardado en lote del cronograma, tarjeta 784) y devuelve las que cambiaron; si cambió alguna, <c>UpdatedAt</c>
    /// toma <paramref name="now"/>. No comprueba el par: lo hace antes <see cref="Project.RescheduleStories"/>, con el índice de la fila.</summary>
    internal List<StoryEditField> Reschedule(DateOnly? startDate, DateOnly? dueDate, DateTimeOffset now)
    {
        var changed = new List<StoryEditField>();
        SetDates(startDate, dueDate, changed);
        if (changed.Count > 0)
        {
            UpdatedAt = now;
        }

        return changed;
    }

    /// <summary>Copia las fechas de hoy como línea base. No toca <see cref="UpdatedAt"/>: nadie editó la historia.</summary>
    internal void CaptureBaseline()
    {
        BaselineStartDate = StartDate;
        BaselineDueDate = DueDate;
    }

    /// <summary>Deja exactamente las que llegan: quita las que sobran, agrega las que faltan y no toca las demás. Devuelve si algo cambió. Las
    /// reglas (del proyecto, sin ciclos) las revisó antes <see cref="Project.SetStoryDependencies"/>, que es quien ve las otras historias.</summary>
    internal bool ReplaceDependencies(IReadOnlyCollection<Guid> dependsOnStoryIds, DateTimeOffset now)
    {
        var wanted = dependsOnStoryIds.ToHashSet();
        var changed = _dependencies.RemoveAll(dependency => !wanted.Contains(dependency.DependsOnStoryId)) > 0;
        wanted.ExceptWith(_dependencies.Select(dependency => dependency.DependsOnStoryId));
        foreach (var dependsOnStoryId in wanted)
        {
            _dependencies.Add(StoryDependency.Create(TenantId, Id, dependsOnStoryId));
            changed = true;
        }

        if (changed)
        {
            UpdatedAt = now;
        }

        return changed;
    }

    internal void ForgetDependencyOn(Guid storyId) =>
        _dependencies.RemoveAll(dependency => dependency.DependsOnStoryId == storyId);

    private void SetDates(DateOnly? startDate, DateOnly? dueDate, List<StoryEditField> changed)
    {
        if (StartDate != startDate)
        {
            StartDate = startDate;
            changed.Add(StoryEditField.StartDate);
        }

        if (DueDate != dueDate)
        {
            DueDate = dueDate;
            changed.Add(StoryEditField.DueDate);
        }
    }

    /// <summary>Calco de <c>ProjectRoleCatalog.Replace</c>: tope, id repetido, id ajeno; después se actualizan los que traen id, nacen los
    /// nuevos, se quitan los que no vienen y cada uno queda en la posición de su índice + 1. Devuelve si algo cambió.</summary>
    private bool ReplaceCriteria(IReadOnlyList<AcceptanceCriterionInput> inputs)
    {
        if (inputs.Count > MaxCriteria)
        {
            throw CriteriaFailed("Criteria", $"Puedes guardar hasta {MaxCriteria} criterios.");
        }

        var seen = new HashSet<Guid>();
        var existing = _criteria.ToDictionary(criterion => criterion.Id);
        for (var index = 0; index < inputs.Count; index++)
        {
            var id = inputs[index].Id;
            if (id is null)
            {
                continue;
            }

            if (!seen.Add(id.Value))
            {
                throw CriteriaFailed($"Criteria[{index}].Id", "Hay criterios repetidos en la lista.");
            }

            if (!existing.ContainsKey(id.Value))
            {
                throw CriteriaFailed(
                    $"Criteria[{index}].Id", "Ese criterio ya no está en la historia; recarga y vuelve a intentar.");
            }
        }

        var changed = _criteria.Count != inputs.Count;
        var next = new List<AcceptanceCriterion>(inputs.Count);
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var position = index + 1;
            if (input.Id is { } id)
            {
                var criterion = existing[id];
                changed |= criterion.Place(input.Text, input.Done, position);
                next.Add(criterion);
            }
            else
            {
                next.Add(AcceptanceCriterion.Create(TenantId, Id, input.Text, input.Done, position));
                changed = true;
            }
        }

        // Los guardados que ya no vienen salen de la colección: EF los borra por huérfanos.
        _criteria.RemoveAll(criterion => !next.Contains(criterion));
        foreach (var criterion in next.Where(criterion => !_criteria.Contains(criterion)))
        {
            _criteria.Add(criterion);
        }

        _criteria.Sort((left, right) => left.Position.CompareTo(right.Position));
        return changed;
    }

    private static ProjectsDomainException CriteriaFailed(string field, string message) =>
        new(
            ProjectsErrorCodes.ValidationFailed,
            "The criteria list is not valid.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeTitle(string title)
    {
        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > TitleMaxLength)
        {
            throw new ArgumentException($"A story title has 1 to {TitleMaxLength} characters.", nameof(title));
        }

        return trimmed;
    }

    private static string? NormalizeDescription(string? description)
    {
        var trimmed = description?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > DescriptionMaxLength)
        {
            throw new ArgumentException($"A story description has up to {DescriptionMaxLength} characters.", nameof(description));
        }

        return trimmed;
    }

    /// <summary>Una historia agregada en el proyecto, sin ítem de origen. El título lo escribe el usuario: se rechaza, no se recorta.</summary>
    internal static ProjectStory Added(
        Guid tenantId,
        Guid projectId,
        Guid? epicId,
        int number,
        string title,
        bool outOfScope,
        Guid? serviceTypeId,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            EpicId = epicId,
            Number = number,
            Title = NormalizeTitle(title),
            Column = StoryColumn.ToDo,
            SourceItemId = null,
            ServiceTypeId = serviceTypeId,
            OutOfScope = outOfScope,
            ActivityCount = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

    internal static ProjectStory FromItem(
        Guid tenantId, Guid projectId, Guid? epicId, int number, QuotedItem item, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            EpicId = epicId,
            Number = number,
            Title = SnapshotText.Fit(item.Text, TitleMaxLength),
            Column = StoryColumn.ToDo,
            SourceItemId = item.Id,
            ServiceTypeId = item.ServiceTypeId,
            OutOfScope = false,
            ActivityCount = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
}
