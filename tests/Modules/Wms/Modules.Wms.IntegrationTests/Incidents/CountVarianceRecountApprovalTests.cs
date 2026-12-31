using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Incidents.CountVarianceStaleApiTests;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskCountApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Incidents;

/// <summary>Quien contó en un conteo no aprueba el ajuste del recuento que lo reemplaza, por más recuentos que haya (tarjeta 988).
/// Parten del conteo de 5 contra 8; cada recuento lo dispara un confirm que mueve el saldo y un aprobador que no contó.</summary>
public sealed class CountVarianceRecountApprovalTests
{
    private static async Task<HttpClient> MemberAsync(QepApiFactory factory, int number) =>
        (await SeedMemberAsync(
            factory,
            $"01900000-0000-7000-8000-0000000000{number}",
            WmsPermissions.DocumentRead,
            WmsPermissions.CountPerform,
            WmsPermissions.AdjustmentApprove)).Client;

    // Toma el siguiente conteo y lo cierra: cada quien aquí puede contar y aprobar.
    private static async Task CountNextAsync(HttpClient counter, Shortage shortage, decimal counted)
    {
        var count = await ReadAsync<TaskDto>(await NextRawAsync(counter, shortage.Setup.WarehouseId));
        Assert.Equal("Count", count.Type);
        var response = await CountRawAsync(
            counter, count.Id, count.Lines[0].Id, CountBody(count.LeaseToken!.Value, shortage.Setup.BinA, counted), NewKey());
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static Task<Guid> ProposedAsync(TestDatabase database) =>
        ScalarAsync<Guid>(database, "SELECT id FROM wms.adjustments WHERE status = 'Proposed'");

    private static async Task<HttpResponseMessage> ApproveAsync(HttpClient approver, TestDatabase database, Guid adjustmentId) =>
        await AdjustmentTestSupport.ActionRawAsync(
            approver,
            adjustmentId,
            "approve",
            new { version = await ScalarAsync<long>(database, "SELECT version FROM wms.adjustments WHERE id = @id", ("id", adjustmentId)) });

    private static async Task AssertStaleAsync(HttpClient approver, TestDatabase database, Guid adjustmentId)
    {
        var response = await ApproveAsync(approver, database, adjustmentId);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
    }

    private static async Task AssertSelfResolutionAsync(HttpClient approver, TestDatabase database, Guid adjustmentId)
    {
        var response = await ApproveAsync(approver, database, adjustmentId);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(response));
    }

    private static async Task AssertApprovedAsync(HttpClient approver, TestDatabase database, Guid adjustmentId)
    {
        var response = await ApproveAsync(approver, database, adjustmentId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Otro faltante sobre la misma clave: deja un Count abierto, de otro origen, y mueve una unidad.
    private static async Task OpenAnotherCountAsync(Shortage shortage)
    {
        var s = shortage.Setup;
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, shortage.Destination, 2)]));
        var next = await ReadAsync<TaskDto>(await NextRawAsync(shortage.ReporterClient, s.WarehouseId));
        var shorted = await ShortRawAsync(
            shortage.ReporterClient, next.Id, next.Lines[0].Id, ShortBody(next.LeaseToken!.Value, 1), NewKey());
        Assert.Equal(HttpStatusCode.OK, shorted.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRejectedVarianceIsLinkedToItsRecount(bool alreadyOpen)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var approver = await MemberAsync(factory, 43);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        var variance = await ScalarAsync<Guid>(database, "SELECT id FROM wms.incidents WHERE type = 'CountVariance'");
        if (alreadyOpen)
        {
            await OpenAnotherCountAsync(shortage);
        }
        else
        {
            await ConfirmOneUnitAsync(shortage);
        }

        await AssertStaleAsync(approver, database, adjustment);

        var recount = await ScalarAsync<Guid>(
            database, "SELECT id FROM wms.tasks WHERE type = 'Count' AND id <> @id", ("id", shortage.CountId));
        Assert.Equal(
            recount,
            await ScalarAsync<Guid>(database, "SELECT recount_task_id FROM wms.incidents WHERE id = @id", ("id", variance)));
    }

    [Fact]
    public async Task TheFirstCounterCannotApproveTheRecount()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var second = await MemberAsync(factory, 42);
        using var third = await MemberAsync(factory, 43);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(third, database, adjustment);
        await CountNextAsync(second, shortage, 4);
        var recounted = await ProposedAsync(database);

        await AssertSelfResolutionAsync(first, database, recounted);
        await AssertApprovedAsync(third, database, recounted);
    }

    [Fact]
    public async Task NeitherOfTheFirstTwoCountersApprovesASecondRecount()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var second = await MemberAsync(factory, 42);
        using var third = await MemberAsync(factory, 43);
        using var fourth = await MemberAsync(factory, 44);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(fourth, database, adjustment);
        await CountNextAsync(second, shortage, 4);
        var recounted = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(fourth, database, recounted);
        await CountNextAsync(third, shortage, 4);
        var last = await ProposedAsync(database);

        await AssertSelfResolutionAsync(first, database, last);
        await AssertSelfResolutionAsync(second, database, last);
        await AssertApprovedAsync(fourth, database, last);
    }

    [Fact]
    public async Task TheRecountOfAReusedCountAlsoExcludesTheFirstCounter()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var second = await MemberAsync(factory, 42);
        using var third = await MemberAsync(factory, 43);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        await OpenAnotherCountAsync(shortage);
        await AssertStaleAsync(third, database, adjustment);
        await CountNextAsync(second, shortage, 4);
        var recounted = await ProposedAsync(database);

        await AssertSelfResolutionAsync(first, database, recounted);
        await AssertApprovedAsync(third, database, recounted);
    }

    // El recuento se cancela y el conteo que sigue lo abre otra novedad: la diferencia vieja sigue apuntando al cancelado.
    [Fact]
    public async Task WhoeverWasRecountedByACancelledCountCannotApproveTheNextOne()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var second = await MemberAsync(factory, 42);
        using var third = await MemberAsync(factory, 43);
        using var fourth = await MemberAsync(factory, 44);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(fourth, database, adjustment);
        await CountNextAsync(second, shortage, 4);
        var recounted = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(fourth, database, recounted);
        var cancelled = await ScalarAsync<Guid>(database, "SELECT id FROM wms.tasks WHERE type = 'Count' AND status = 'Ready'");
        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.tasks WHERE id = @id", ("id", cancelled));
        var cancel = await shortage.Setup.Manager.PostAsJsonAsync(
            $"{TasksUrl()}/{cancelled}/cancel", new { reason = "No hay quién cuente", version }, TestContext.Current.CancellationToken);
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await BodyAsync(cancel));
        await OpenAnotherCountAsync(shortage);
        await CountNextAsync(third, shortage, 3);
        var last = await ProposedAsync(database);

        await AssertSelfResolutionAsync(first, database, last);
        await AssertSelfResolutionAsync(second, database, last);
        await AssertApprovedAsync(fourth, database, last);
    }

    // DA-45 no se amplió: la regla nueva es sólo para aprobar.
    [Fact]
    public async Task TheFirstCounterCanStillDoTheRecount()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var shortage = await ArrangeShortageAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var first = await MemberAsync(factory, 41);
        using var third = await MemberAsync(factory, 43);
        await CountNextAsync(first, shortage, 5);
        var adjustment = await ProposedAsync(database);
        await ConfirmOneUnitAsync(shortage);
        await AssertStaleAsync(third, database, adjustment);

        await CountNextAsync(first, shortage, 4);

        await AssertApprovedAsync(third, database, await ProposedAsync(database));
    }
}
