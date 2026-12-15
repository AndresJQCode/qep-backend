using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Support.Application;
using Modules.Support.Domain;
using static Modules.Support.IntegrationTests.SupportApiHarness;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 (CA-2 y CA-6, lado de Soporte): lo que la cotización de proyecto le hace a su tarea de estimación. Cada prueba
/// siembra la tarea con origen por <see cref="ISupportOriginTasks"/>, como la radica la cotización. Soporte, el responsable y la traza son
/// reales; los eventos del outbox se leen como los lee su consumidor.
/// </summary>
public sealed class SupportProjectQuotationEventsConsumerTests(SharedSupportHost host) : IClassFixture<SharedSupportHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid QuotationId = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");

    private sealed record World(SupportTicketScenario Manager, Guid Assignee, Guid TaskId)
    {
        public QepApiFactory Factory => Manager.Factory;

        public Guid TenantId => Manager.TenantId;
    }

    private async Task<World> StartAsync()
    {
        var factory = await host.StartTestAsync();
        var manager = await SupportTicketScenario.StartAsync(factory);
        var assignee = await SeedMemberAsync(
            factory, $"tomas-{Guid.CreateVersion7():N}@example.com", "Tomás Rueda", "advisor", tenantId: manager.Tenant);
        var task = await SeedOriginTaskAsync(factory, manager.TenantId, manager.CallerMemberId, assignee, QuotationId);
        return new World(manager, assignee, task.Id);
    }

    // El aplicador no guarda: guarda quien lo llama, en su transacción (el procesador). Acá, la unidad de trabajo del módulo.
    private static async Task<bool> ApplyAsync(
        World world, SupportOriginEvent @event, Guid? quotationId = null, Guid? taskId = null, Guid? tenantId = null)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var changed = await scope.ServiceProvider.GetRequiredService<SupportOriginTaskApplier>().ApplyAsync(
            @event, tenantId ?? world.TenantId, quotationId ?? QuotationId, taskId ?? world.TaskId, DateTimeOffset.UtcNow, Ct);
        await scope.ServiceProvider.GetRequiredService<ISupportUnitOfWork>().SaveChangesAsync(Ct);
        return changed is not null;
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

        Assert.True(await ApplyAsync(world, SupportOriginEvent.EstimationStarted));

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
    }

    // CA-2: pasar a precio resuelve la tarea y suelta al responsable como un cambio manual.
    [Fact]
    public async Task ScopeSubmittedResolvesTheTaskAndReleasesItsAssignee()
    {
        var world = await StartAsync();
        await ApplyAsync(world, SupportOriginEvent.EstimationStarted);

        Assert.True(await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted));

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Resolved, task.Status);
        Assert.NotNull(task.ResolvedAt);
        var release = Assert.Single(await ReleasesAsync(world));
        Assert.Equal("Resolved", release.GetProperty("reason").GetString());
        Assert.Equal(world.Assignee, release.GetProperty("formerAssigneeMemberId").GetGuid());
        Assert.Equal(world.TaskId, release.GetProperty("ticketId").GetGuid());
        Assert.True(release.GetProperty("isInternal").GetBoolean());
        Assert.Equal(2, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketStatusChanged, world.TaskId.ToString()));
    }

    // CA-2: devolver a estimación reabre la tarea.
    [Fact]
    public async Task ReturnedToEstimationReopensAResolvedTask()
    {
        var world = await StartAsync();
        await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted);
        Assert.Equal(SupportTicketStatus.Resolved, (await TaskAsync(world)).Status);

        Assert.True(await ApplyAsync(world, SupportOriginEvent.ReturnedToEstimation));

        Assert.Equal(SupportTicketStatus.Open, (await TaskAsync(world)).Status);
        // Reabrir no suelta a nadie: la única liberación es la de haberla resuelto.
        Assert.Single(await ReleasesAsync(world));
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

        foreach (var @event in Enum.GetValues<SupportOriginEvent>())
        {
            Assert.False(await ApplyAsync(world, @event));
        }

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.Closed, task.Status);
        Assert.Equal(version, task.Version);
        Assert.Equal(events, (await EventsAsync(world)).Count);
    }

    [Fact]
    public async Task AnEventForAnotherQuotationOrANonTaskChangesNothing()
    {
        var world = await StartAsync();
        var customerTicket = SupportTicketScenario.Id(await world.Manager.CreateAsync());

        Assert.False(await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted, quotationId: Guid.NewGuid()));
        Assert.False(await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted, taskId: customerTicket));
        Assert.False(await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted, taskId: Guid.NewGuid()));
        Assert.False(await ApplyAsync(world, SupportOriginEvent.ScopeSubmitted, tenantId: Guid.NewGuid()));

        var task = await TaskAsync(world);
        Assert.Equal(SupportTicketStatus.New, task.Status);
        Assert.Equal(1L, task.Version);
        var customer = await TaskAsync(world, customerTicket);
        Assert.Equal(SupportTicketStatus.New, customer.Status);
        Assert.Empty(await ReleasesAsync(world));
    }
}
