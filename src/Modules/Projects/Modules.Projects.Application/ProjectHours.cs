using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que el aviso de horas lee del proyecto, sin cargar el agregado: el nombre, el responsable y el alcance cotizado.</summary>
public sealed record ProjectHoursFacts(string Name, Guid ResponsibleMemberId, QuotedScope? Scope);

/// <summary>
/// El estimado de un proyecto donde un dato roto no puede tumbar a quien lo pide: la lista de la empresa (tarjeta 812) y el guardado de las horas.
/// El cálculo es puro, en memoria: lo que lance es un dato de ese proyecto, así que se registra y queda sin estimado. El tablero de ese proyecto
/// sigue fallando, para no mostrar un dato roto disfrazado.
/// </summary>
internal static partial class ProjectEstimate
{
    public static int? MinutesOf(Guid projectId, QuotedScope? scope, ILogger logger)
    {
        try
        {
            return scope?.EstimatedMinutes();
        }
        catch (Exception exception)
        {
            LogUnestimatedScope(logger, projectId, exception.GetType().Name);
            return null;
        }
    }

    // Sin el nombre del proyecto, el contenido ni el mensaje de la excepción, que puede traer el dato.
    [LoggerMessage(Level = LogLevel.Error, Message = "The estimate of project {ProjectId} cannot be calculated ({ExceptionType}); it is treated as having none.")]
    private static partial void LogUnestimatedScope(ILogger logger, Guid projectId, string exceptionType);
}

/// <summary>
/// Guarda un cambio de minutos o de estimado y decide el aviso de consumo de horas en la misma transacción (tarjeta 790). Quien cambia los
/// minutos dentro del alcance o el estimado guarda por acá. El orden importa: primero el cambio, después el candado del proyecto y, ya con él,
/// las lecturas. Leer antes del candado pierde el aviso cuando dos registros sólo juntos cruzan un umbral; con el candado, el segundo espera el
/// commit del primero y su suma lo incluye. El estimado también se relee ahí: el <see cref="Project"/> cargado puede ser anterior a una fase
/// agregada en paralelo. Es el último candado que se toma, así que después sólo se escriben la fila del aviso y el outbox. Pasar el estimado
/// nunca rechaza el cambio, y un alcance roto tampoco (tarjeta 812): sin estimado calculable o sin poder leerlo, se registra y se guarda sin aviso.
/// </summary>
public sealed class ProjectHoursWriter(
    IProjectsUnitOfWork unitOfWork,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    IProjectHoursNoticeRepository notices,
    IProjectHoursEventPublisher events,
    ILogger<ProjectHoursWriter> logger)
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
        if (facts is null || ProjectEstimate.MinutesOf(projectId, facts.Scope, logger) is not { } estimated)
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
