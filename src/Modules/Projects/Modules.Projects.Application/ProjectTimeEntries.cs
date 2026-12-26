using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ListStoryTimeEntriesQuery(Guid TenantId, Guid ProjectId, Guid StoryId) : IQuery<TimeEntryListDto>;

public sealed record LogTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, TimeEntryWriteRequest Request)
    : ICommand<TimeEntryListDto>;

public sealed record UpdateTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, Guid EntryId, TimeEntryWriteRequest Request)
    : ICommand<TimeEntryListDto>;

public sealed record DeleteTimeEntryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, Guid EntryId) : ICommand<TimeEntryListDto>;

/// <summary>
/// Texto libre (<c>note</c>) ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. Las
/// claves quedan <c>date</c>, <c>minutes</c> y <c>note</c>. La fecha futura <b>no</b> va acá: depende del «hoy» del tenant (zona horaria,
/// con I/O) y la da el dominio con su código <c>projects.time_entry.future_date</c>. Los minutos van de 1 a
/// <see cref="TimeEntry.MaxManualMinutes"/>, <b>salvo en modo edición</b> (<see cref="TimeEntryWriteValidation.ValidateEditingAsync"/>): ahí sólo
/// aplica el mínimo, porque unos minutos sin cambios de un registro del cronómetro pueden pasar del tope y el dominio (<c>TimeEntry.Edit</c>) es quien
/// decide, con el mismo 422 y campo, si los que cambian caben.
/// </summary>
public sealed class TimeEntryWriteValidator : AbstractValidator<TimeEntryWriteRequest>
{
    public TimeEntryWriteValidator()
    {
        RuleFor(request => request.Date)
            .NotNull().WithMessage("Elige la fecha.");
        RuleFor(request => request.Minutes)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Escribe los minutos.")
            .GreaterThanOrEqualTo(1).WithMessage(TimeEntry.MinutesRangeMessage)
            .LessThanOrEqualTo(TimeEntry.MaxManualMinutes)
            .When((_, context) => !context.RootContextData.ContainsKey(TimeEntryWriteValidation.EditingKey), ApplyConditionTo.CurrentValidator)
            .WithMessage(TimeEntry.MinutesRangeMessage);
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= TimeEntry.NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {TimeEntry.NoteMaxLength} caracteres.");
    }
}

/// <summary>Corre el validador del cuerpo en modo edición: sin el tope superior de los minutos, que en una edición decide el dominio
/// porque es el único que conoce los minutos guardados.</summary>
internal static class TimeEntryWriteValidation
{
    public const string EditingKey = "TimeEntryEditing";

    public static async Task ValidateEditingAsync(
        IValidator<TimeEntryWriteRequest> validator, TimeEntryWriteRequest request, CancellationToken cancellationToken)
    {
        var context = ValidationContext<TimeEntryWriteRequest>.CreateWithOptions(request, options => options.ThrowOnFailures());
        context.RootContextData[EditingKey] = true;
        await validator.ValidateAsync(context, cancellationToken);
    }
}

/// <summary>
/// La lista de registros de una historia tal como la sección Tiempo la dibuja, compartida por leer, registrar, editar y borrar (calco de
/// <see cref="ProjectStoryDetailComposer"/>): una consulta de lista y <b>una</b> llamada a <c>FindNamesAsync</c> con los autores, sin una
/// consulta por fila. <c>TotalMinutes</c> es la suma de la lista. <c>CanEdit</c> lo decide el servidor: con el proyecto activo, quien gestiona
/// o el autor con <c>projects.work</c>; con el proyecto pausado o el registro ya cobrado, nadie (editar respondería 422), aunque sea suyo.
/// El estado de los cobros de la lista se pide en una sola consulta.
/// </summary>
public sealed class TimeEntryListComposer(
    IExecutionContext executionContext,
    ITimeEntryRepository timeEntries,
    IProjectsMemberDirectory members,
    ProjectsCaller caller)
{
    public async Task<TimeEntryListDto> ComposeAsync(Guid tenantId, Project project, Guid storyId, CancellationToken cancellationToken)
    {
        var entries = await timeEntries.ListByStoryAsync(tenantId, storyId, cancellationToken);
        var names = await members.FindNamesAsync(tenantId, entries.Select(entry => entry.MemberId).Distinct().ToList(), cancellationToken);
        var callerMemberId = await caller.FindAsync(tenantId, cancellationToken);
        var manages = executionContext.HasPermission(ProjectsPermissions.Manage);
        var works = executionContext.HasPermission(ProjectsPermissions.Work);
        var chargeIds = entries.Where(entry => entry.ChargeId is not null).Select(entry => entry.ChargeId!.Value).Distinct().ToList();
        IReadOnlyDictionary<Guid, ProjectChargeStatus> statuses = chargeIds.Count == 0
            ? new Dictionary<Guid, ProjectChargeStatus>()
            : await timeEntries.FindChargeStatusesAsync(tenantId, chargeIds, cancellationToken);

        bool Billed(TimeEntry entry)
        {
            ProjectChargeStatus? status = entry.ChargeId is { } id && statuses.TryGetValue(id, out var found) ? found : null;
            return TimeEntryBilling.StateOf(entry.Billable, status) == TimeEntryState.Billed;
        }

        bool CanEdit(TimeEntry entry) =>
            project.Status == ProjectStatus.Active
            && !Billed(entry)
            && (manages || works)
            && TimeEntryAccess.CanWrite(manages, callerMemberId, entry.MemberId);

        return new TimeEntryListDto(
            entries
                .Select(entry => new TimeEntryDto(
                    entry.Id,
                    entry.MemberId,
                    names.GetValueOrDefault(entry.MemberId) ?? ProjectBoardComposer.NoName,
                    entry.Date,
                    entry.Minutes,
                    entry.Note,
                    entry.Source.ToString(),
                    CanEdit(entry),
                    entry.Billable,
                    Billed(entry)))
                .ToList(),
            entries.Sum(entry => entry.Minutes));
    }
}

/// <summary>Los registros de una historia (spec 2026-12-20). Orden: permiso de leer (403), proyecto 404, historia 404. La ruta de otra
/// empresa ya fue 403 por <see cref="ProjectsAuthorization"/>.</summary>
public sealed class ListStoryTimeEntriesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    TimeEntryListComposer composer)
    : IQueryHandler<ListStoryTimeEntriesQuery, TimeEntryListDto>
{
    public async Task<TimeEntryListDto> HandleAsync(ListStoryTimeEntriesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadAsync(
            projects, query.TenantId, query.ProjectId, query.StoryId, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, project, story.Id, cancellationToken);
    }
}

/// <summary>
/// Registra tiempo a mano (spec 2026-12-20). Orden: permiso de trabajar (403), validador (422 <c>validation.failed</c>), membresía (403; el
/// registro se atribuye a una membresía), proyecto 404, historia 404, el estado (409 <c>finished</c> o 422 <c>paused</c>) y después 422 <c>future_date</c>, con
/// el «hoy» del tenant (<see cref="ITenantClock"/>, nunca la fecha de la máquina). No pide <c>If-Match</c> ni sube la versión del proyecto.
/// Devuelve la lista entera con el total (BFF).
/// </summary>
public sealed class LogTimeEntryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    IValidator<TimeEntryWriteRequest> validator,
    ProjectsCaller caller,
    TimeEntryListComposer composer)
    : ICommandHandler<LogTimeEntryCommand, TimeEntryListDto>
{
    public async Task<TimeEntryListDto> HandleAsync(LogTimeEntryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Work, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var memberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadAsync(
            projects, command.TenantId, command.ProjectId, command.StoryId, cancellationToken);
        ProjectConflicts.EnsureWritable(project.Status);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);

        // El validador ya garantizó que la fecha y los minutos no son nulos.
        var request = command.Request;
        var entry = project.LogTime(
            story.Id, memberId, new TimeEntryValues(request.Date!.Value, request.Minutes!.Value, request.Note), calendar.Today, calendar.UtcNow);
        timeEntries.Add(entry);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.TimeEntryCreated,
            ProjectsAuditActions.Resources.TimeEntry,
            entry.Id.ToString(),
            "success",
            entry.Note is null ? ["date", "minutes"] : ["date", "minutes", "note"],
            calendar.UtcNow);
        await hours.SaveTimeAsync(command.TenantId, project.Id, project.Id, calendar.UtcNow, cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, story.Id, cancellationToken);
    }
}

/// <summary>
/// Edita un registro de tiempo (spec 2026-12-20): sólo el autor o quien gestiona. Orden: permiso de trabajar o gestionar (403), validador
/// (422), membresía (puede faltar: un gestor sin membresía edita el de otra persona), proyecto 404, historia 404, registro 404 (la búsqueda
/// va por tenant, historia e id), <b>dueño</b> (403 <c>projects.time_entry.not_owner</c>, nunca 404: el registro existe), el estado (409
/// <c>finished</c> o 422 <c>paused</c>) y después <c>future_date</c>. El validador va en modo edición (sin el tope de 1440 minutos): unos minutos iguales a los
/// guardados pasan, y los que cambian a más de 1440 dan 422 <c>validation.failed</c> en <c>minutes</c> desde el dominio, <b>después</b> del 403 de
/// dueño, de los 404 y de <c>paused</c> y <c>future_date</c>. Sin cambios no audita ni guarda. La auditoría lleva los nombres del contrato de los campos
/// que cambiaron.
/// </summary>
public sealed class UpdateTimeEntryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    IValidator<TimeEntryWriteRequest> validator,
    ProjectsCaller caller,
    TimeEntryListComposer composer)
    : ICommandHandler<UpdateTimeEntryCommand, TimeEntryListDto>
{
    public async Task<TimeEntryListDto> HandleAsync(UpdateTimeEntryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureCanWriteTimeEntryAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await TimeEntryWriteValidation.ValidateEditingAsync(validator, command.Request, cancellationToken);

        var (project, story, entry) = await TimeEntryAccess.LoadAsync(
            executionContext, projects, timeEntries, caller, command.TenantId, command.ProjectId, command.StoryId, command.EntryId, cancellationToken);
        ProjectConflicts.EnsureWritable(project.Status);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var chargeStatus = await TimeEntryAccess.ChargeStatusOfAsync(timeEntries, command.TenantId, entry, cancellationToken);

        var request = command.Request;
        var changed = project.EditTimeEntry(
            entry, new TimeEntryValues(request.Date!.Value, request.Minutes!.Value, request.Note), calendar.Today, calendar.UtcNow, chargeStatus);
        if (changed.Count > 0)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.TimeEntryUpdated,
                ProjectsAuditActions.Resources.TimeEntry,
                entry.Id.ToString(),
                "success",
                ProjectTimeEntryFields.ContractNames(changed),
                calendar.UtcNow);
            // Sólo los minutos mueven el consumo de horas; la fecha y la nota se guardan sin su candado.
            var counted = changed.Contains(TimeEntryField.Minutes) ? project.Id : (Guid?)null;
            await hours.SaveTimeAsync(command.TenantId, project.Id, counted, calendar.UtcNow, cancellationToken);
        }

        return await composer.ComposeAsync(command.TenantId, project, story.Id, cancellationToken);
    }
}

/// <summary>
/// Borra un registro de tiempo (spec 2026-12-20): el mismo orden que editar hasta el dueño, y después el estado (409 <c>finished</c> o 422 <c>paused</c>). El
/// agregado no quita nada por sí mismo: el handler lo saca del repositorio cuando el guardián deja pasar. Devuelve la lista que queda, con su
/// total, y no 204: la sección Tiempo repinta sin un segundo viaje (BFF).
/// </summary>
public sealed class DeleteTimeEntryHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    TimeEntryListComposer composer)
    : ICommandHandler<DeleteTimeEntryCommand, TimeEntryListDto>
{
    private static readonly string[] ChangedFields = ["timeEntry"];

    public async Task<TimeEntryListDto> HandleAsync(DeleteTimeEntryCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureCanWriteTimeEntryAsync(executionContext, tenantModules, command.TenantId, cancellationToken);

        var (project, story, entry) = await TimeEntryAccess.LoadAsync(
            executionContext, projects, timeEntries, caller, command.TenantId, command.ProjectId, command.StoryId, command.EntryId, cancellationToken);

        ProjectConflicts.EnsureWritable(project.Status);
        project.RemoveTimeEntry(entry, await TimeEntryAccess.ChargeStatusOfAsync(timeEntries, command.TenantId, entry, cancellationToken));
        timeEntries.Remove(entry);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.TimeEntryDeleted,
            ProjectsAuditActions.Resources.TimeEntry,
            entry.Id.ToString(),
            "success",
            ChangedFields,
            clock.UtcNow);
        await hours.SaveTimeAsync(command.TenantId, project.Id, project.Id, clock.UtcNow, cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, story.Id, cancellationToken);
    }
}

/// <summary>Lo que editar y borrar comparten, en el orden del spec: membresía (puede faltar), proyecto 404, historia 404, registro 404 y
/// dueño 403. El dueño se decide después de encontrar el registro: uno que no es suyo y sin <c>projects.manage</c> es 403
/// <c>not_owner</c>, no 404, y va antes que el 422 <c>paused</c> del agregado.</summary>
internal static class TimeEntryAccess
{
    public static async Task<(Project Project, ProjectStory Story, TimeEntry Entry)> LoadAsync(
        IExecutionContext executionContext,
        IProjectRepository projects,
        ITimeEntryRepository timeEntries,
        ProjectsCaller caller,
        Guid tenantId,
        Guid projectId,
        Guid storyId,
        Guid entryId,
        CancellationToken cancellationToken)
    {
        var callerMemberId = await caller.FindAsync(tenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadAsync(projects, tenantId, projectId, storyId, cancellationToken);
        var entry = await timeEntries.FindAsync(tenantId, story.Id, entryId, cancellationToken)
            ?? throw ProjectsNotFound.TimeEntry(entryId);
        if (!CanWrite(executionContext.HasPermission(ProjectsPermissions.Manage), callerMemberId, entry.MemberId))
        {
            throw ProjectsAuthorization.NotOwner();
        }

        return (project, story, entry);
    }

    /// <summary>El estado del cobro que reclama el registro, o <c>null</c> si nadie lo reclama (sin consulta). Es lo que el agregado necesita para
    /// decidir si el registro ya se cobró (<see cref="TimeEntryBilling"/>).</summary>
    public static async Task<ProjectChargeStatus?> ChargeStatusOfAsync(
        ITimeEntryRepository timeEntries, Guid tenantId, TimeEntry entry, CancellationToken cancellationToken)
    {
        if (entry.ChargeId is not { } chargeId)
        {
            return null;
        }

        var statuses = await timeEntries.FindChargeStatusesAsync(tenantId, [chargeId], cancellationToken);
        return statuses.TryGetValue(chargeId, out var status) ? status : null;
    }

    /// <summary>La regla única de quién puede escribir un registro: su autor, o quien tiene <c>projects.manage</c>. La usan editar y borrar
    /// (403 <c>not_owner</c>) y la bandera <c>canEdit</c> de la lista.</summary>
    public static bool CanWrite(bool manages, Guid? callerMemberId, Guid entryMemberId) =>
        manages || callerMemberId == entryMemberId;
}

/// <summary>Los nombres de los campos de un registro de tiempo en el contrato HTTP y en la auditoría (<c>changed_fields</c>): el dominio sólo
/// conoce <see cref="TimeEntryField"/> y esta traducción vive en Application (calco de <see cref="ProjectStoryEditFields"/>). Conserva el
/// orden recibido.</summary>
internal static class ProjectTimeEntryFields
{
    public static IReadOnlyCollection<string> ContractNames(IReadOnlyList<TimeEntryField> fields) =>
        fields.Select(field => field switch
        {
            TimeEntryField.Date => "date",
            TimeEntryField.Minutes => "minutes",
            TimeEntryField.Note => "note",
            _ => throw new ArgumentOutOfRangeException(nameof(fields), field, "The field has no contract name."),
        }).ToList();
}
