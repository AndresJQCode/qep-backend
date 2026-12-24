using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Support.Application;
using Modules.Support.Domain;
using Modules.Support.Infrastructure.Messaging;
using Npgsql;
using Qep.Testing;
using static Modules.Support.IntegrationTests.SupportApiHarness;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 (CA-2 y CA-6, lado de Soporte): lo que la cotización de proyecto le hace a su tarea de estimación, por el outbox de
/// plataforma. Cada prueba siembra la tarea con origen por <see cref="ISupportOriginTasks"/>, como la radica la cotización, y un mensaje
/// con el payload del contrato escrito a mano; después vacía el procesador a mano (host propio, sin los workers de Soporte). Soporte, el
/// responsable, la traza y la auditoría son reales.
/// </summary>
public sealed class SupportProjectQuotationEventsConsumerTests(SupportHostWithoutWorkers host) : IClassFixture<SupportHostWithoutWorkers>
{
    private const string Started = "quotations.project-quotation.estimation-started.v1";
    private const string Submitted = "quotations.project-quotation.scope-submitted.v1";
    private const string Returned = "quotations.project-quotation.returned-to-estimation.v1";
    private const string Consumer = "support.project-quotation-events";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid QuotationId = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");

    private sealed record World(SupportTicketScenario Manager, Guid Assignee, Guid TaskId)
    {
        public QepApiFactory Factory => Manager.Factory;

        public Guid TenantId => Manager.TenantId;
    }

    private async Task<World> StartAsync()
    {
        var factory = host.Factory;
        var manager = await SupportTicketScenario.StartAsync(factory);
        var assignee = await SeedMemberAsync(
            factory, $"tomas-{Guid.CreateVersion7():N}@example.com", "Tomás Rueda", "advisor", tenantId: manager.Tenant);
        var task = await SeedOriginTaskAsync(factory, manager.TenantId, manager.CallerMemberId, assignee, QuotationId);
        return new World(manager, assignee, task.Id);
    }

    // Los payloads del contrato de la cotización (ProjectQuotationEventNames), escritos a mano.
    private static string Payload(
        World world, string eventName, Guid? quotationId = null, Guid? estimationTaskId = null, bool withoutTask = false, long? version = null)
    {
        var task = withoutTask ? "null" : $"\"{estimationTaskId ?? world.TaskId}\"";
        var quotation = quotationId ?? QuotationId;
        return eventName == Submitted
            ? $$"""
              {"tenantId":"{{world.TenantId}}","quotationId":"{{quotation}}","quotationNumber":"QUO-0001","name":"Portal de pacientes",
               "leadMemberId":"{{world.Manager.CallerMemberId}}","submittedByMemberId":"{{world.Assignee}}","version":{{version ?? 4}},
               "occurredAt":"2026-12-15T10:00:00+00:00","estimationTaskId":{{task}}}
              """
            : $$"""
              {"tenantId":"{{world.TenantId}}","quotationId":"{{quotation}}","estimationTaskId":{{task}},"version":{{version ?? (eventName == Returned ? 5 : 3)}},
               "occurredAt":"2026-12-15T10:00:00+00:00"}
              """;
    }

    private static async Task DrainAsync(QepApiFactory factory)
    {
        var processor = factory.Services.GetRequiredService<SupportProjectQuotationEventsProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    /// <summary>Publica el evento en el outbox y vacía el consumidor; devuelve el id del mensaje.</summary>
    private static async Task<Guid> DeliverAsync(
        World world,
        string eventName,
        Guid? quotationId = null,
        Guid? taskId = null,
        bool withoutTask = false,
        string? rawPayload = null,
        long? version = null)
    {
        var id = await SeedOutboxMessageAsync(
            world.Factory,
            eventName,
            rawPayload ?? Payload(world, eventName, quotationId, taskId, withoutTask, version),
            (quotationId ?? QuotationId).ToString("D"));
        await DrainAsync(world.Factory);
        return id;
    }

    private static async Task<bool> IsProcessedAsync(QepApiFactory factory, Guid messageId)
    {
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM support.inbox_messages WHERE consumer = @consumer AND message_id = @id AND processed_at IS NOT NULL",
            connection);
        command.Parameters.AddWithValue("consumer", Consumer);
        command.Parameters.AddWithValue("id", messageId);
        return (long)(await command.ExecuteScalarAsync(Ct))! == 1;
    }

    private static async Task<SupportTicket> TaskAsync(World world, Guid? id = null) =>
        await SupportTicketSeed.FindTicketAsync(world.Factory, world.TenantId, new SupportTicketId(id ?? world.TaskId));

    private static async Task<IReadOnlyList<SupportTicketEvent>> EventsAsync(World world)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISupportTicketRepository>()
            .ListEventsAsync(world.TenantId, new SupportTicketId(world.TaskId), Ct);
    }

    private static async Task<IReadOnlyList<JsonElement>> ReleasesAsync(World world) =>
        (await SupportOutboxRowsAsync(world.Factory, world.TaskId))
        .Where(row => row.StartsWith("support.ticket.assignee-released.v1|", StringComparison.Ordinal))
        .Select(row => JsonDocument.Parse(row.Split('|', 2)[1]).RootElement)
        .ToList();

    // CA-2: el primer guardado con horas pone la tarea en curso.
    [Fact]
    public async Task EstimationStartedPutsAPendingTaskInProgress()
    {
        var world = await StartAsync();

        var message = await DeliverAsync(world, Started);

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Open, task.Status);
        Assert.Equal(2L, task.Version);
        var change = (await EventsAsync(world))[^1];
        Assert.Equal(SupportTicketEventKind.StatusChanged, change.Kind);
        Assert.Null(change.ActorMemberId);
        var details = JsonDocument.Parse(change.Details).RootElement;
        Assert.Equal("New", details.GetProperty("from").GetString());
        Assert.Equal("Open", details.GetProperty("to").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketStatusChanged, world.TaskId.ToString()));
        Assert.Empty(await ReleasesAsync(world));
        Assert.True(await IsProcessedAsync(world.Factory, message));
    }

    // CA-2: pasar a precio resuelve la tarea y suelta al responsable como un cambio manual.
    [Fact]
    public async Task ScopeSubmittedResolvesTheTaskAndReleasesItsAssignee()
    {
        var world = await StartAsync();
        await DeliverAsync(world, Started);

        var message = await DeliverAsync(world, Submitted);

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Resolved, task.Status);
        Assert.NotNull(task.ResolvedAt);
        var release = Assert.Single(await ReleasesAsync(world));
        Assert.Equal("Resolved", release.GetProperty("reason").GetString());
        Assert.Equal(world.Assignee, release.GetProperty("formerAssigneeMemberId").GetGuid());
        Assert.Equal(world.TaskId, release.GetProperty("ticketId").GetGuid());
        Assert.True(release.GetProperty("isInternal").GetBoolean());
        Assert.Equal(2, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketStatusChanged, world.TaskId.ToString()));
        Assert.True(await IsProcessedAsync(world.Factory, message));
    }

    // CA-2: devolver a estimación reabre la tarea.
    [Fact]
    public async Task ReturnedToEstimationReopensAResolvedTask()
    {
        var world = await StartAsync();
        await DeliverAsync(world, Submitted);
        Assert.Equal(SupportTicketStatus.Resolved, (await TaskAsync(world)).Status);

        var message = await DeliverAsync(world, Returned);

        Assert.Equal(SupportTicketStatus.Open, (await TaskAsync(world)).Status);
        // Reabrir no suelta a nadie: la única liberación es la de haberla resuelto.
        Assert.Single(await ReleasesAsync(world));
        Assert.True(await IsProcessedAsync(world.Factory, message));
    }

    // D-17: los eventos llevan la versión de la cotización y Soporte guarda la última aplicada por tarea. Si «devuelta a estimación»
    // (versión mayor) llega antes que un «pasó a precio» retrasado (versión menor), éste se descarta: la tarea queda como corresponde a la
    // versión mayor y no se resuelve con la cotización ya devuelta.
    [Fact]
    public async Task AnOlderVersionArrivingAfterANewerOneIsDiscarded()
    {
        var world = await StartAsync();
        await DeliverAsync(world, Started, version: 3);
        var returned = await DeliverAsync(world, Returned, version: 6);
        Assert.Equal(SupportTicketStatus.Open, (await TaskAsync(world)).Status);

        var late = await DeliverAsync(world, Submitted, version: 5);

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Open, task.Status);
        Assert.Empty(await ReleasesAsync(world));
        Assert.Equal(1, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketStatusChanged, world.TaskId.ToString()));
        Assert.True(await IsProcessedAsync(world.Factory, returned));
        Assert.True(await IsProcessedAsync(world.Factory, late));

        // Uno de la misma versión que ya se aplicó tampoco vuelve a moverla; uno de versión mayor sí.
        await DeliverAsync(world, Submitted, version: 6);
        Assert.Equal(SupportTicketStatus.Open, (await TaskAsync(world)).Status);
        await DeliverAsync(world, Submitted, version: 7);
        Assert.Equal(SupportTicketStatus.Resolved, (await TaskAsync(world)).Status);
    }

    // CA-2: una cerrada sigue cerrada.
    [Fact]
    public async Task AClosedTaskStaysClosed()
    {
        var world = await StartAsync();
        var ticket = await world.Manager.DetailAsync(world.TaskId);
        foreach (var status in new[] { "Open", "Resolved", "Closed" })
        {
            ticket = await world.Manager.MoveAsync(ticket, status);
        }

        var version = (await TaskAsync(world)).Version;
        var events = (await EventsAsync(world)).Count;
        var releases = (await ReleasesAsync(world)).Count;

        var messages = new List<Guid>();
        foreach (var eventName in new[] { Started, Submitted, Returned })
        {
            messages.Add(await DeliverAsync(world, eventName));
        }

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Closed, task.Status);
        Assert.Equal(version, task.Version);
        Assert.Equal(events, (await EventsAsync(world)).Count);
        Assert.Equal(releases, (await ReleasesAsync(world)).Count);
        foreach (var message in messages)
        {
            Assert.True(await IsProcessedAsync(world.Factory, message));
        }
    }

    [Fact]
    public async Task AnEventWithoutEstimationTaskOrForAnotherQuotationChangesNothing()
    {
        var world = await StartAsync();
        var customerTicket = SupportTicketScenario.Id(await world.Manager.CreateAsync());

        var messages = new[]
        {
            await DeliverAsync(world, Submitted, withoutTask: true),
            await DeliverAsync(world, Submitted, quotationId: Guid.NewGuid()),
            await DeliverAsync(world, Submitted, taskId: customerTicket),
            await DeliverAsync(world, Started, taskId: Guid.NewGuid()),
        };

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.New, task.Status);
        Assert.Equal(1L, task.Version);
        Assert.Equal(SupportTicketStatus.New, (await TaskAsync(world, customerTicket)).Status);
        Assert.Empty(await ReleasesAsync(world));
        foreach (var message in messages)
        {
            Assert.True(await IsProcessedAsync(world.Factory, message));
        }
    }

    // CA-6: el consumidor de Soporte no escribe nada de una empresa en eliminación.
    [Fact]
    public async Task AnEventOfATenantBeingDeletedIsProcessedWithoutEffect()
    {
        var world = await StartAsync();
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(world.Factory.Services, world.TenantId);

        var messages = new[] { await DeliverAsync(world, Started), await DeliverAsync(world, Submitted) };

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.New, task.Status);
        Assert.Equal(1L, task.Version);
        Assert.Single(await EventsAsync(world));
        Assert.Equal(0, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketStatusChanged, world.TaskId.ToString()));
        Assert.Empty(await ReleasesAsync(world));
        foreach (var message in messages)
        {
            Assert.True(await IsProcessedAsync(world.Factory, message));
        }
    }

    [Fact]
    public async Task AMalformedPayloadIsMarkedProcessed()
    {
        var world = await StartAsync();

        var messages = new[]
        {
            await DeliverAsync(world, Started, rawPayload: """{"tenantId":"no-es-un-guid"}"""),
            await DeliverAsync(world, Submitted, rawPayload: "[]"),
        };

        Assert.Equal(SupportTicketStatus.New, (await TaskAsync(world)).Status);
        foreach (var message in messages)
        {
            Assert.True(await IsProcessedAsync(world.Factory, message));
        }
    }

    // El reclamo del inbox deja que sólo una réplica aplique el evento.
    [Fact]
    public async Task TwoReplicasApplyAnEventOnce()
    {
        var world = await StartAsync();
        var message = await SeedOutboxMessageAsync(world.Factory, Started, Payload(world, Started), QuotationId.ToString("D"));
        var scopes = world.Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var first = new SupportProjectQuotationEventsProcessor(scopes, NullLogger<SupportProjectQuotationEventsProcessor>.Instance);
        var second = new SupportProjectQuotationEventsProcessor(scopes, NullLogger<SupportProjectQuotationEventsProcessor>.Instance);

        await Task.WhenAll(first.ProcessBatchAsync(Ct), second.ProcessBatchAsync(Ct));

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Open, task.Status);
        Assert.Equal(2L, task.Version);
        Assert.Equal(1, (await EventsAsync(world)).Count(change => change.Kind == SupportTicketEventKind.StatusChanged));
        Assert.True(await IsProcessedAsync(world.Factory, message));
    }
}
