using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Workers;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T6 §5.3 y las desviaciones V-1 a V-4 (aprobadas por el owner el 2026-12-01) contra el esquema real: un picking cuyo
/// reclamo vence con mercancía en la mano queda en <c>NeedsRecovery</c>, sólo su reclamante lo retoma, mientras lo tiene no recibe otra
/// tarea y «Mis tareas» se lo muestra. La mercancía se toma sólo en el dominio (sin ledger): estas pruebas no miran saldos. El barrido no
/// corre solo en las pruebas: se llama <c>RunOnceAsync</c> con su propio <c>now</c> y el reclamante no está conectado al hub (V-22).</summary>
public sealed class PickRecoveryApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskLeaseSweeper SweeperOf(QepApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<TaskLeaseSweeper>().Single();

    private static Task<(Guid MemberId, HttpClient Client)> SeedPickerAsync(QepApiFactory factory, string subject = OperatorSubject) =>
        SeedMemberAsync(factory, subject, WmsPermissions.DocumentRead, WmsPermissions.PickPerform);

    private static Task<HttpResponseMessage> ClaimRawAsync(HttpClient client, Guid taskId) =>
        client.PostAsJsonAsync($"{TasksUrl()}/{taskId}/claim", new { deviceId = "zebra-01" }, Ct);

    private static async Task<string> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("code").GetString()!;
    }

    private static async Task<Guid> TaskIdOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("taskId").GetGuid();
    }

    [Fact]
    public async Task TheSweeperSendsAPickWithStockInHandToNeedsRecovery()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var member = Guid.CreateVersion7();
        var claimedAt = DateTimeOffset.UtcNow;
        var task = HoldingPick(s, member, at: claimedAt);
        await SaveAsync(factory, task);

        var expired = await SweeperOf(factory).RunOnceAsync(claimedAt.AddMinutes(16), Ct);

        Assert.Equal(1, expired);
        var reloaded = await ReloadAsync(factory, task);
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, reloaded.Status);
        // El reclamo y el token se conservan: es lo que deja retomarla.
        Assert.Equal((member, task.LeaseToken), (reloaded.ClaimedByMemberId!.Value, reloaded.LeaseToken));
        Assert.Null(reloaded.LeaseExpiresAt);
        Assert.Equal(2, reloaded.Lines[0].QuantityTaken);
        Assert.Equal(TaskEventKind.NeedsRecovery, History(reloaded)[^1].Kind);
        Assert.DoesNotContain(reloaded.Events, value => value.Kind == TaskEventKind.LeaseExpired);
    }

    // Spec T6 §5.3 y §6.4: retener o desasignar una NeedsRecovery (siempre con mercancía en la mano) es 422 wms.task.stock_in_hand
    // con quantityInHand, no wms.task.invalid_transition.
    [Theory]
    [InlineData("hold")]
    [InlineData("unassign")]
    public async Task HoldingOrUnassigningANeedsRecoveryIs422StockInHand(string action)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var task = RecoveringPick(s, Guid.CreateVersion7(), taken: 2);
        await SaveAsync(factory, task);
        var reloaded = await ReloadAsync(factory, task);

        var response = await s.Manager.PostAsJsonAsync($"{TasksUrl()}/{task.Id}/{action}", new { version = reloaded.Version }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal("wms.task.stock_in_hand", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(2m, problem.RootElement.GetProperty("quantityInHand").GetDecimal());
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, (await ReloadAsync(factory, task)).Status);
    }

    [Fact]
    public async Task TheSweeperStillReturnsAPickWithNothingInHandToThePool()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var claimedAt = DateTimeOffset.UtcNow;
        var task = NewPick(s, createdAt: claimedAt);
        task.Claim(Guid.CreateVersion7(), "zebra-01", claimedAt);
        await SaveAsync(factory, task);

        Assert.Equal(1, await SweeperOf(factory).RunOnceAsync(claimedAt.AddMinutes(16), Ct));

        var reloaded = await ReloadAsync(factory, task);
        Assert.Equal(WarehouseTaskStatus.Ready, reloaded.Status);
        Assert.Equal(TaskEventKind.LeaseExpired, History(reloaded)[^1].Kind);
    }

    // Foco de revisión 1 (V-1): pausar con mercancía en la mano deja el picking en NeedsRecovery a los 15 min, y el mismo operario, de
    // nuevo disponible, lo retoma con «siguiente» desde el mismo celular y con el mismo token, sin el supervisor.
    [Fact]
    public async Task APausedOperatorsPickGoesToNeedsRecoveryAndResumesWithNext()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (member, client) = await SeedPickerAsync(factory);
        await Availability.AvailabilityApiSupport.PutAsync(client, "Available", s.WarehouseId);
        var task = HoldingPick(s, member);
        await SaveAsync(factory, task);

        await Availability.AvailabilityApiSupport.PutAsync(client, "Paused", s.WarehouseId, "Meal");
        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(16), Ct);
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, (await ReloadAsync(factory, task)).Status);
        await Availability.AvailabilityApiSupport.PutAsync(client, "Available", s.WarehouseId);
        var response = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resumed = await ReadAsync<TaskDto>(response);
        Assert.Equal((task.Id, "InProgress", task.LeaseToken), (resumed.Id, resumed.Status, resumed.LeaseToken));
    }

    [Fact]
    public async Task TheClaimantResumesItsNeedsRecoveryWithClaim()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (member, client) = await SeedPickerAsync(factory);
        var task = RecoveringPick(s, member);
        await SaveAsync(factory, task);

        var response = await ClaimRawAsync(client, task.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resumed = await ReadAsync<TaskDto>(response);
        Assert.Equal(("InProgress", task.LeaseToken), (resumed.Status, resumed.LeaseToken));
    }

    [Fact]
    public async Task AnotherOperatorCannotClaimANeedsRecovery()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (member, _) = await SeedPickerAsync(factory);
        var (_, other) = await SeedPickerAsync(factory, SecondOperatorSubject);
        var task = RecoveringPick(s, member);
        await SaveAsync(factory, task);

        var response = await ClaimRawAsync(other, task.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.not_offered", await CodeOfAsync(response));
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, (await ReloadAsync(factory, task)).Status);
    }

    // V-2 (b): con mercancía en la mano no se reclama otra tarea; el 409 dice cuál hay que retomar.
    [Fact]
    public async Task ClaimingAnotherTaskWhileHoldingANeedsRecoveryIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (member, client) = await SeedPickerAsync(factory);
        var recovering = RecoveringPick(s, member);
        var another = NewPick(s);
        another.Assign(member, Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        await SaveAsync(factory, recovering, another);

        var response = await ClaimRawAsync(client, another.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.task.member_busy", await CodeOfAsync(response));
        Assert.Equal(recovering.Id, await TaskIdOfAsync(response));
        Assert.Equal(WarehouseTaskStatus.Assigned, (await ReloadAsync(factory, another)).Status);
    }

    // V-2 (c): «siguiente» en otra bodega, el mismo 409 que con una tarea en curso.
    [Fact]
    public async Task NextInAnotherWarehouseWhileHoldingANeedsRecoveryIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var other = await CreateWarehouseAsync(s.Manager, "MED");
        var (member, client) = await SeedPickerAsync(factory);
        var recovering = RecoveringPick(s, member);
        await SaveAsync(factory, recovering);

        var response = await NextRawAsync(client, other.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.task.member_busy", await CodeOfAsync(response));
        Assert.Equal(recovering.Id, await TaskIdOfAsync(response));
    }

    // V-3: la NeedsRecovery del llamador sale en «Mis tareas», con su estado.
    [Fact]
    public async Task MyTasksListsTheNeedsRecoveryOfTheCaller()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (member, client) = await SeedPickerAsync(factory);
        var (otherMember, _) = await SeedPickerAsync(factory, SecondOperatorSubject);
        var mine = RecoveringPick(s, member);
        var someoneElses = RecoveringPick(s, otherMember);
        await SaveAsync(factory, mine, someoneElses);

        var response = await client.GetAsync($"{TasksUrl()}/mine?warehouseId={s.WarehouseId}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tasks = await ReadAsync<MyTasksDto>(response);
        Assert.Null(tasks.Current);
        var listed = Assert.Single(tasks.Assigned);
        Assert.Equal((mine.Id, "NeedsRecovery"), (listed.Id, listed.Status));
    }
}
