using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Audit.Infrastructure.Messaging;

// Camino de auditoría operativa (ADR 0019): proyecta al almacén append-only audit.entries
// los eventos de auditoría publicados en el Outbox de plataforma. Es idempotente por el
// inbox propio de este módulo, con clave (consumidor, id de mensaje de outbox); cada
// mensaje se commitea independiente y se aísla con su propio try (tarjeta 551): una falla se
// loguea y el lote sigue con el siguiente, así que un mensaje malo no detiene la proyección de
// todos los tenants. Lo que reintentar no arregla se aparta: un payload que no se puede leer, o un
// dato que Postgres rechaza (clase 22, p. ej. 22001 por resource_id varchar(150)) se marca en el
// inbox sin escribir la entrada y queda en el outbox, logueado con su id; reproyectarlo es borrar
// su fila de audit.inbox_messages. La marca lleva además set_aside_at (tarjeta 720): la purga del
// outbox de una empresa eliminada no borra un apartado, porque esa fila es su única copia. Lo demás (conexión, timeout, otra réplica que ya lo proyectó) se
// reintenta en el tick siguiente. Las auditorías críticas/de seguridad no van por acá — se escriben
// atómicas en la transacción del productor.
internal sealed partial class AuditProjectionWorker(
    IQueueDoorbell doorbell,
    IServiceScopeFactory scopeFactory,
    ILogger<AuditProjectionWorker> logger) : BackgroundService
{
    private const string Consumer = "audit.projection";
    internal const string EventName = "platform.audit.recorded.v1";
    private const int BatchSize = 50;
    // Costo en reposo contra una base compartida: nadie espera la proyección de forma interactiva.
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    [LoggerMessage(Level = LogLevel.Error, Message = "Audit projection tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Audit projection set aside outbox message {MessageId}: it cannot be projected; it stays in the outbox.")]
    private static partial void LogMessageSetAside(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit projection failed for outbox message {MessageId}; it will be retried.")]
    private static partial void LogMessageFailed(ILogger logger, Exception exception, Guid messageId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Spec 2026-11-13 (Valkey), D-7: espera el timbre de su cola hasta la red de seguridad; con el área apagada o
        // Valkey caído, su intervalo de hoy. Sólo el apagado sale del bucle; cualquier otra falla se loguea y sigue.
        using var listener = doorbell.Listen(DoorbellQueues.Outbox);
        await DoorbellPolling.RunAsync(
            listener,
            PollInterval,
            DoorbellQueues.SafetyNet(DoorbellQueues.Outbox),
            async _ =>
            {
                try
                {
                    return await ProcessBatchAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                }

                return false;
            },
            stoppingToken);
    }

    // internal: una prueba de integración la invoca directo (con el worker del host apagado) para afirmar el resultado.
    internal async Task<bool> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();

        var pending = await SimpleInbox
            .ExcludeProcessed<AuditInboxMessage, OutboxRecord>(
                dbContext.Outbox.Where(record => record.EventName == EventName),
                dbContext,
                Consumer)
            .OrderBy(record => record.OccurredAt)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        var failed = false;
        foreach (var record in pending)
        {
            try
            {
                await ProjectAsync(dbContext, clock, record, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Una falla que puede pasar (conexión, timeout, otra réplica) no frena a los demás: se descarta lo rastreado de este
                // mensaje y, sin inbox, vuelve en el tick siguiente.
                LogMessageFailed(logger, exception, record.Id);
                dbContext.ChangeTracker.Clear();
                failed = true;
            }
        }

        // Con un reintento pendiente no se vuelve a sondear de inmediato: el mismo mensaje fallaría en bucle.
        return !failed && pending.Count == BatchSize;
    }

    private async Task ProjectAsync(
        AuditDbContext dbContext,
        IClock clock,
        OutboxRecord record,
        CancellationToken cancellationToken)
    {
        if (!TryParsePayload(record.PayloadJson, out var entry, out var parseError))
        {
            await SetAsideAsync(dbContext, clock, record, parseError!, cancellationToken);
            return;
        }

        dbContext.Entries.Add(entry!);
        SimpleInbox.MarkProcessed<AuditInboxMessage>(dbContext, Consumer, record.Id, clock.UtcNow);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsDataException(exception))
        {
            // Postgres rechaza el dato mismo (valor demasiado largo, texto inválido): reintentar no lo arregla.
            dbContext.ChangeTracker.Clear();
            await SetAsideAsync(dbContext, clock, record, exception, cancellationToken);
        }
    }

    // Marca el mensaje en el inbox, con set_aside_at, sin escribir la entrada: sale de la cola de pendientes, pero su fila de outbox queda
    // para reproyectarla.
    private async Task SetAsideAsync(
        AuditDbContext dbContext,
        IClock clock,
        OutboxRecord record,
        Exception reason,
        CancellationToken cancellationToken)
    {
        LogMessageSetAside(logger, reason, record.Id);
        dbContext.Inbox.Add(AuditInboxMessage.SetAside(Consumer, record.Id, clock.UtcNow));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    // «Data Exception» de Postgres (SQLSTATE clase 22): 22001 valor demasiado largo, 22P05 carácter sin equivalente, 22021 secuencia de
    // bytes inválida... El dato no cambia entre un tick y el siguiente.
    private static bool IsDataException(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState.StartsWith("22", StringComparison.Ordinal);

    // Sólo se atrapa lo que dice «el payload no se puede leer»: JsonDocument.Parse y los GetProperty/GetGuid/GetDateTimeOffset.
    private static bool TryParsePayload(string payloadJson, out AuditEntry? entry, out Exception? error)
    {
        try
        {
            entry = ParsePayload(payloadJson);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is JsonException
            or KeyNotFoundException
            or FormatException
            or InvalidOperationException)
        {
            entry = null;
            error = exception;
            return false;
        }
    }

    private static AuditEntry ParsePayload(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;

        Guid? tenantId = root.TryGetProperty("tenantId", out var tenant)
            && tenant.ValueKind is not JsonValueKind.Null
            ? tenant.GetGuid()
            : null;
        var actorType = root.TryGetProperty("actorType", out var actor)
            && Enum.TryParse<AuditActorType>(actor.GetString(), out var parsed)
            ? parsed
            : AuditActorType.System;
        var changedFields = root.TryGetProperty("changedFields", out var changes)
            && changes.ValueKind is JsonValueKind.Array
            ? changes.GetRawText()
            : "[]";

        return AuditEntry.Create(
            tenantId,
            root.GetProperty("actorId").GetGuid(),
            actorType,
            root.GetProperty("action").GetString() ?? string.Empty,
            root.GetProperty("resourceType").GetString() ?? string.Empty,
            root.GetProperty("resourceId").GetString() ?? string.Empty,
            root.TryGetProperty("outcome", out var outcome) ? outcome.GetString() ?? string.Empty : string.Empty,
            changedFields,
            root.TryGetProperty("source", out var source) ? source.GetString() ?? string.Empty : string.Empty,
            root.GetProperty("occurredAt").GetDateTimeOffset());
    }
}
