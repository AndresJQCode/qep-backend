using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Support.Application;
using Modules.Support.Domain;
using Npgsql;
using static Modules.Support.IntegrationTests.SupportApiHarness;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 (CA-1, lado de Soporte): el contrato de servicio <see cref="ISupportOriginTasks"/>, por el que la cotización de
/// proyecto radica sus tareas. Se resuelve del contenedor, como lo hace el adaptador de Bootstrapper. Soporte, el responsable y la
/// membresía se siembran de verdad. Host compartido, un tenant por prueba.
/// </summary>
public sealed class SupportOriginTasksTests(SharedSupportHost host) : IClassFixture<SharedSupportHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid QuotationId = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");
    private static readonly Guid OtherQuotationId = Guid.Parse("0193a000-0000-7000-8000-0000000000b2");

    private sealed record World(SupportTicketScenario Manager, Guid Assignee)
    {
        public QepApiFactory Factory => Manager.Factory;

        public Guid TenantId => Manager.TenantId;

        public Guid Creator => Manager.CallerMemberId;
    }

    private async Task<World> StartAsync()
    {
        var factory = await host.StartTestAsync();
        var manager = await SupportTicketScenario.StartAsync(factory);
        var assignee = await SeedMemberAsync(
            factory, $"tomas-{Guid.CreateVersion7():N}@example.com", "Tomás Rueda", "advisor", tenantId: manager.Tenant);
        return new World(manager, assignee);
    }

    private static SupportOriginTaskDraft Draft(
        World world, Guid key, Guid? originId = null, string subject = "Estimar alcance y horas", DateOnly? dueOn = null) =>
        new(
            world.TenantId,
            key,
            SupportTaskOriginKind.ProjectQuotation,
            originId ?? QuotationId,
            "QUO-0001 · Portal de pacientes",
            subject,
            "Estimar el alcance y las horas del proyecto.",
            world.Assignee,
            dueOn,
            world.Creator,
            Guid.Parse(world.Manager.SubjectId));

    private static async Task<SupportOriginTaskResult> CreateAsync(World world, SupportOriginTaskDraft draft)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISupportOriginTasks>().CreateAsync(draft, Ct);
    }

    private static async Task<long> RowsWithKeyAsync(World world, Guid key)
    {
        var connectionString = world.Factory.Services
            .GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM support.tickets WHERE client_request_id = @key", connection);
        command.Parameters.AddWithValue("key", key);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<SupportOriginTaskView?> FindByKeyAsync(World world, Guid key, Guid originId)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISupportOriginTasks>().FindByClientRequestAsync(
            world.TenantId, SupportTaskOriginKind.ProjectQuotation, originId, key, Ct);
    }

    // D-3: Soporte recuerda que la tarea se radicó para seguir los eventos de su origen; el reintento lo ve.
    [Fact]
    public async Task ATaskFiledToFollowItsOriginRemembersIt()
    {
        var world = await StartAsync();
        var following = Guid.NewGuid();
        var common = Guid.NewGuid();

        var created = await CreateAsync(world, Draft(world, following) with { FollowsOriginEvents = true });
        await CreateAsync(world, Draft(world, common));

        Assert.True(created.Task!.FollowsOriginEvents);
        Assert.True((await FindByKeyAsync(world, following, QuotationId))!.FollowsOriginEvents);
        Assert.False((await FindByKeyAsync(world, common, QuotationId))!.FollowsOriginEvents);
        var again = await CreateAsync(world, Draft(world, following) with { FollowsOriginEvents = true });
        Assert.Equal(SupportOriginTaskOutcome.Repeated, again.Outcome);
        Assert.True(again.Task!.FollowsOriginEvents);
    }

    // El reintento del mismo pedido se reconoce por la clave y el origen, sin radicar nada; otra clave u otro origen no es de esa tarea.
    [Fact]
    public async Task FindingByClientRequestOnlyAnswersTheTaskOfThatKeyAndOrigin()
    {
        var world = await StartAsync();
        var key = Guid.NewGuid();
        var created = await CreateAsync(world, Draft(world, key));

        var found = await FindByKeyAsync(world, key, QuotationId);

        Assert.Equal(created.Task!.Id, found!.Id);
        Assert.Null(await FindByKeyAsync(world, Guid.NewGuid(), QuotationId));
        Assert.Null(await FindByKeyAsync(world, key, OtherQuotationId));
        Assert.Equal(1, await RowsWithKeyAsync(world, key));
    }

    [Fact]
    public async Task CreatingATaskWithAnOriginFilesAnInternalTask()
    {
        var world = await StartAsync();
        var key = Guid.NewGuid();
        var dueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);

        var result = await CreateAsync(world, Draft(world, key, dueOn: dueOn));

        Assert.Equal(SupportOriginTaskOutcome.Created, result.Outcome);
        var task = result.Task!;
        Assert.StartsWith("SOP-", task.Number, StringComparison.Ordinal);
        Assert.Equal("Estimar alcance y horas", task.Subject);
        Assert.Equal(world.Assignee, task.AssigneeMemberId);
        Assert.Equal("Tomás Rueda", task.AssigneeName);
        Assert.Equal(dueOn, task.DueOn);
        Assert.Equal(SupportTicketStatus.New, task.Status);
        Assert.Null(task.ResolvedAt);
        Assert.Null(task.ClosedAt);

        var stored = await SupportTicketSeed.FindTicketAsync(world.Factory, world.TenantId, new SupportTicketId(task.Id));
        Assert.True(stored.IsInternal);
        Assert.Equal(SupportTaskOriginKind.ProjectQuotation, stored.Origin!.Kind);
        Assert.Equal(QuotationId, stored.Origin.Id);
        Assert.Equal("QUO-0001 · Portal de pacientes", stored.Origin.Label);
        Assert.Equal(key, stored.ClientRequestId);
        Assert.Equal(world.Creator, stored.CreatedByMemberId);
        Assert.Equal(1, await CountAuditEntriesAsync(world.Factory, SupportAuditActions.TicketCreated, task.Id.ToString()));
        var assigned = Assert.Single(await SupportOutboxRowsAsync(world.Factory, task.Id));
        Assert.StartsWith("support.ticket.task-assigned.v1|", assigned, StringComparison.Ordinal);
        Assert.Equal(
            world.Assignee,
            JsonDocument.Parse(assigned.Split('|', 2)[1]).RootElement.GetProperty("assigneeMemberId").GetGuid());
    }

    // CA-1: un reintento no duplica la tarea.
    [Fact]
    public async Task TheSameKeyReturnsTheSameTask()
    {
        var world = await StartAsync();
        var key = Guid.NewGuid();

        var first = await CreateAsync(world, Draft(world, key));
        var second = await CreateAsync(world, Draft(world, key));

        Assert.Equal(SupportOriginTaskOutcome.Created, first.Outcome);
        Assert.Equal(SupportOriginTaskOutcome.Repeated, second.Outcome);
        Assert.Equal(first.Task!.Id, second.Task!.Id);
        Assert.Equal(first.Task.Number, second.Task.Number);
        Assert.Equal(1, await RowsWithKeyAsync(world, key));
    }

    [Fact]
    public async Task TheSameKeyWithAnotherOriginIsKeyTaken()
    {
        var world = await StartAsync();
        var key = Guid.NewGuid();
        var first = await CreateAsync(world, Draft(world, key));

        var second = await CreateAsync(world, Draft(world, key, OtherQuotationId));

        Assert.Equal(SupportOriginTaskOutcome.KeyTaken, second.Outcome);
        Assert.Null(second.Task);
        Assert.Equal(1, await RowsWithKeyAsync(world, key));
        Assert.Equal(
            QuotationId,
            (await SupportTicketSeed.FindTicketAsync(world.Factory, world.TenantId, new SupportTicketId(first.Task!.Id))).Origin!.Id);
    }

    [Fact]
    public async Task TwoConcurrentCallsWithTheSameKeyFileOneTask()
    {
        var world = await StartAsync();
        var key = Guid.NewGuid();

        var results = await Task.WhenAll(CreateAsync(world, Draft(world, key)), CreateAsync(world, Draft(world, key)));

        Assert.Equal(
            [SupportOriginTaskOutcome.Created, SupportOriginTaskOutcome.Repeated],
            results.Select(result => result.Outcome).Order().ToArray());
        Assert.Equal(results[0].Task!.Id, results[1].Task!.Id);
        Assert.Equal(1, await RowsWithKeyAsync(world, key));
    }

    [Fact]
    public async Task ListingByOriginReturnsOnlyThatQuotationsTasksInNumberOrder()
    {
        var world = await StartAsync();
        var first = await CreateAsync(world, Draft(world, Guid.NewGuid(), subject: "Estimar alcance y horas"));
        await CreateAsync(world, Draft(world, Guid.NewGuid(), OtherQuotationId, "Una tarea de otra cotización"));
        var second = await CreateAsync(world, Draft(world, Guid.NewGuid(), subject: "Revisar la documentación de la API de agendas"));
        var third = await CreateAsync(world, Draft(world, Guid.NewGuid(), subject: "Preparar la presentación"));
        await SupportTicketSeed.UpdateTicketAsync(
            world.Factory,
            world.TenantId,
            new SupportTicketId(second.Task!.Id),
            ticket => ticket.ChangeStatus(SupportTicketStatus.Open, world.Creator, DateTimeOffset.UtcNow, SupportTicketSeed.Clock));
        var other = await StartAsync();
        await CreateAsync(other, Draft(other, Guid.NewGuid(), subject: "Una tarea de otro tenant"));

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var tasks = await scope.ServiceProvider.GetRequiredService<ISupportOriginTasks>()
            .ListAsync(world.TenantId, SupportTaskOriginKind.ProjectQuotation, QuotationId, Ct);

        Assert.Equal(
            ["Estimar alcance y horas", "Revisar la documentación de la API de agendas", "Preparar la presentación"],
            tasks.Select(task => task.Subject).ToArray());
        Assert.Equal([first.Task!.Id, second.Task.Id, third.Task!.Id], tasks.Select(task => task.Id).ToArray());
        Assert.Equal(
            [SupportTicketStatus.New, SupportTicketStatus.Open, SupportTicketStatus.New], tasks.Select(task => task.Status).ToArray());
        Assert.All(tasks, task => Assert.Equal("Tomás Rueda", task.AssigneeName));
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ISupportOriginTasks>()
            .ListAsync(other.TenantId, SupportTaskOriginKind.ProjectQuotation, OtherQuotationId, Ct));
    }

    [Fact]
    public async Task FindingATaskIsByTenantAndId()
    {
        var world = await StartAsync();
        var created = (await CreateAsync(world, Draft(world, Guid.NewGuid()))).Task!;
        var customerTicket = SupportTicketScenario.Id(await world.Manager.CreateAsync());

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISupportOriginTasks>();

        Assert.Equal(created.Id, (await service.FindAsync(world.TenantId, created.Id, Ct))!.Id);
        Assert.Null(await service.FindAsync(Guid.NewGuid(), created.Id, Ct));
        Assert.Null(await service.FindAsync(world.TenantId, customerTicket, Ct));
    }

    [Fact]
    public async Task AnAssigneeWhoCannotUseTasksIsRejected()
    {
        var world = await StartAsync();
        var removed = await SeedMemberAsync(
            world.Factory, $"retirado-{Guid.CreateVersion7():N}@example.com", "Camila Ortiz", "advisor", removed: true, tenantId: world.Manager.Tenant);

        var ex = await Assert.ThrowsAsync<SupportDomainException>(
            () => CreateAsync(world, Draft(world, Guid.NewGuid()) with { AssigneeMemberId = removed }));

        Assert.Equal(SupportErrorCodes.AssigneeInvalid, ex.Code);
    }
}
