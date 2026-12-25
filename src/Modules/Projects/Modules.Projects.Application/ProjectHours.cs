using BuildingBlocks.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que el aviso de horas lee del proyecto, sin cargar el agregado: el nombre, el responsable y el alcance cotizado.</summary>
public sealed record ProjectHoursFacts(string Name, Guid ResponsibleMemberId, QuotedScope? Scope);

/// <summary>
/// Guarda un cambio de minutos o de estimado y decide el aviso de consumo de horas en la misma transacción (tarjeta 790). Quien cambia los
/// minutos dentro del alcance o el estimado guarda por acá. El orden importa: primero el cambio, después el candado del proyecto y, ya con él,
/// las lecturas. Leer antes del candado pierde el aviso cuando dos registros sólo juntos cruzan un umbral; con el candado, el segundo espera el
/// commit del primero y su suma lo incluye. El estimado también se relee ahí: el <see cref="Project"/> cargado puede ser anterior a una fase
/// agregada en paralelo. Es el último candado que se toma, así que después sólo se escriben la fila del aviso y el outbox. Pasar el estimado
/// nunca rechaza el cambio.
/// </summary>
public sealed class ProjectHoursWriter(
    IProjectsUnitOfWork unitOfWork,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    IProjectHoursNoticeRepository notices,
    IProjectHoursEventPublisher events)
{
    public async Task SaveAsync(Guid tenantId, Guid projectId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await unitOfWork.LockHoursAsync(tenantId, projectId, cancellationToken);
        await NotifyAsync(tenantId, projectId, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task NotifyAsync(Guid tenantId, Guid projectId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var facts = await projects.FindHoursFactsAsync(tenantId, projectId, cancellationToken);
        if (facts?.Scope?.EstimatedMinutes() is not { } estimated)
        {
            return;
        }

        var sums = await timeEntries.SumInScopeMinutesByProjectAsync(tenantId, [projectId], cancellationToken);
        var logged = sums.GetValueOrDefault(projectId);
        var consumption = new HoursConsumption(logged, estimated);
        if (consumption.Status is not { } status)
        {
            return;
        }

        var stored = await notices.FindAsync(tenantId, projectId, cancellationToken);
        var notice = stored ?? ProjectHoursNotice.Start(tenantId, projectId, now);
        var level = notice.Level;
        var crossed = notice.Observe(status, now);
        if (notice.Level == level)
        {
            return;
        }

        if (stored is null)
        {
            notices.Add(notice);
        }

        if (crossed)
        {
            events.PublishThresholdReached(
                tenantId, projectId, facts.Name, facts.ResponsibleMemberId, consumption, notice.Sent, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
