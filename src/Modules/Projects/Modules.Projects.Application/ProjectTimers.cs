using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetMyTimerQuery(Guid TenantId) : IQuery<RunningTimerDto?>;

public sealed record StartStoryTimerCommand(Guid TenantId, Guid ProjectId, Guid StoryId) : ICommand<RunningTimerDto>;

public sealed record StopMyTimerCommand(Guid TenantId) : ICommand<StoppedTimerDto?>;

/// <summary>
/// El cronómetro corriendo de quien llama (spec 2026-12-20, rebanada 7), para el aviso global y la tarjeta que lo pinta corriendo. Orden:
/// permiso de trabajar (403), membresía (sin ella no puede haber cronómetro: <c>null</c>, el endpoint responde 204) y la proyección. El
/// nombre del proyecto, la clave y el título de la historia salen de una sola consulta.
/// </summary>
public sealed class GetMyTimerHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ProjectsCaller caller,
    IStoryTimerRepository timers)
    : IQueryHandler<GetMyTimerQuery, RunningTimerDto?>
{
    public async Task<RunningTimerDto?> HandleAsync(GetMyTimerQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Work, cancellationToken);

        if (await caller.FindAsync(query.TenantId, cancellationToken) is not { } memberId)
        {
            return null;
        }

        var row = await timers.FindRunningRowAsync(query.TenantId, memberId, cancellationToken);
        return row is null
            ? null
            : new RunningTimerDto(
                row.ProjectId, row.ProjectName, row.StoryId, ProjectStory.KeyOf(row.StoryNumber), row.StoryTitle, row.StartedAt);
    }
}

/// <summary>
/// Arranca el cronómetro de quien llama en una historia (spec 2026-12-20, rebanada 7). Un cronómetro por persona: si tenía otro corriendo en
/// otra historia, lo detiene primero y guarda su registro, todo en el mismo <c>SaveChanges</c>. Orden: permiso de trabajar (403), membresía
/// (403; el registro se atribuye a una membresía), proyecto 404, historia 404, y el estado (409 <c>finished</c> o 422 <c>paused</c>), que va
/// <b>antes</b> de tocar el cronómetro anterior: arrancar en un proyecto que no admite trabajo no detiene el que corre. Al guardar se relee el
/// estado con la fila retenida (<see cref="ProjectHoursWriter"/>). Arrancar en la historia que ya corre devuelve el cronómetro actual sin
/// detenerlo, sin crear un registro y sin auditar: un doble clic no deja un registro de un minuto. No pide <c>If-Match</c> ni sube la versión del
/// proyecto: el tiempo no es parte del tablero que protege la versión. La carrera de dos arranques de la misma persona la cierra el índice único
/// (412 en <c>ProjectsUnitOfWork</c>).
/// </summary>
public sealed class StartStoryTimerHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IStoryTimerRepository timers,
    ITimeEntryRepository timeEntries,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller)
    : ICommandHandler<StartStoryTimerCommand, RunningTimerDto>
{
    public async Task<RunningTimerDto> HandleAsync(StartStoryTimerCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Work, cancellationToken);
        var memberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        var (project, story) = await ProjectStoryLoader.LoadAsync(
            projects, command.TenantId, command.ProjectId, command.StoryId, cancellationToken);
        ProjectConflicts.EnsureWritable(project.Status);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);

        var started = project.StartTimer(story.Id, memberId, calendar.UtcNow);

        var running = await timers.FindRunningAsync(command.TenantId, memberId, cancellationToken);
        if (running is not null && running.StoryId == story.Id)
        {
            return ToDto(project, story, running.StartedAt);
        }

        var stopped = running is null
            ? null
            : TimerStopping.Stop(executionContext, auditPublisher, timers, timeEntries, command.TenantId, running, calendar);

        timers.Add(started);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.TimerStarted,
            ProjectsAuditActions.Resources.Timer,
            started.Id.ToString(),
            "success",
            ["storyId", "startedAt"],
            calendar.UtcNow);
        // Las horas son del proyecto del cronómetro que se detuvo, que puede no ser éste.
        await hours.SaveTimeAsync(command.TenantId, project.Id, stopped?.ProjectId, calendar.UtcNow, cancellationToken);

        return ToDto(project, story, started.StartedAt);
    }

    private static RunningTimerDto ToDto(Project project, ProjectStory story, DateTimeOffset startedAt) =>
        new(project.Id, project.Name, story.Id, story.Key, story.Title, startedAt);
}

/// <summary>
/// Detiene el cronómetro de quien llama y crea su registro (spec 2026-12-20, rebanada 7): minutos hacia arriba, mínimo 1, en la fecha local
/// del inicio. Detener se permite con el proyecto pausado, así que este handler <b>no carga el proyecto ni pregunta por la pausa</b>. Sin
/// membresía o sin cronómetro devuelve <c>null</c> (204). Devuelve el registro y los minutos que la historia suma ahora, para que la
/// tarjeta repinte sus horas sin releer el tablero (BFF).
/// </summary>
public sealed class StopMyTimerHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IStoryTimerRepository timers,
    ITimeEntryRepository timeEntries,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller)
    : ICommandHandler<StopMyTimerCommand, StoppedTimerDto?>
{
    public async Task<StoppedTimerDto?> HandleAsync(StopMyTimerCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Work, cancellationToken);
        if (await caller.FindAsync(command.TenantId, cancellationToken) is not { } memberId)
        {
            return null;
        }

        var running = await timers.FindRunningAsync(command.TenantId, memberId, cancellationToken);
        if (running is null)
        {
            return null;
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var entry = TimerStopping.Stop(executionContext, auditPublisher, timers, timeEntries, command.TenantId, running, calendar);
        await hours.SaveAsync(command.TenantId, entry.ProjectId, calendar.UtcNow, cancellationToken);

        var sums = await timeEntries.SumMinutesByStoryAsync(command.TenantId, entry.ProjectId, cancellationToken);
        return new StoppedTimerDto(
            entry.ProjectId, entry.StoryId, entry.Id, entry.Date, entry.Minutes, sums.GetValueOrDefault(entry.StoryId));
    }
}

/// <summary>El cuerpo que comparten arrancar (detiene el anterior) y detener (calco de <see cref="ProjectStatusFlow"/>): detiene el
/// cronómetro, lo quita, agrega el registro y publica las dos entradas de auditoría, para que el <c>SaveChanges</c> del llamador las guarde
/// juntas. El cronómetro puede ser de otro proyecto, incluso de uno pausado: detener siempre se permite.</summary>
internal static class TimerStopping
{
    private static readonly string[] TimerFields = ["timer"];

    private static readonly string[] EntryFields = ["date", "minutes", "source"];

    public static TimeEntry Stop(
        IExecutionContext executionContext,
        IProjectsAuditPublisher auditPublisher,
        IStoryTimerRepository timers,
        ITimeEntryRepository timeEntries,
        Guid tenantId,
        StoryTimer running,
        TenantCalendar calendar)
    {
        var startedOn = DateOnly.FromDateTime(calendar.ToLocal(running.StartedAt).DateTime);
        var entry = running.Stop(calendar.UtcNow, startedOn);
        timers.Remove(running);
        timeEntries.Add(entry);
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.TimerStopped,
            ProjectsAuditActions.Resources.Timer,
            running.Id.ToString(),
            "success",
            TimerFields,
            calendar.UtcNow);
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.TimeEntryCreated,
            ProjectsAuditActions.Resources.TimeEntry,
            entry.Id.ToString(),
            "success",
            EntryFields,
            calendar.UtcNow);
        return entry;
    }
}
