using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Incidents.CountVarianceStaleApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskCountApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Incidents;

/// <summary>Sin <c>wms.stock.read</c> un conteo sigue siendo a ciegas después de contado: ni las novedades, ni sus ajustes, ni los
/// errores dicen lo que había (tarjeta 988).</summary>
public sealed class CountVarianceVisibilityApiTests
{
    private const string ApproverSubject = "01900000-0000-7000-8000-000000000006";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpClient> MemberAsync(QepApiFactory factory, string subject, params string[] permissions) =>
        SeedMemberAsync(factory, subject, permissions).ContinueWith(task => task.Result.Client, TaskScheduler.Default);

    [Fact]
    public async Task AStaleCountDoesNotSayTheBalanceWithoutStockRead()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (shortage, adjustmentId, _, counter) = await ArrangeCountedAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var _k = counter;
        using var approver = await MemberAsync(
            factory, ApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.adjustments WHERE id = @id", ("id", adjustmentId));
        await ConfirmOneUnitAsync(shortage);

        var response = await AdjustmentTestSupport.ActionRawAsync(approver, adjustmentId, "approve", new { version });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
        var body = await BodyAsync(response);
        Assert.Contains("Se pidió un conteo nuevo.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("había", body, StringComparison.Ordinal);
        Assert.Contains(
            "había 8 y ahora hay 7",
            await ScalarAsync<string>(database, "SELECT reject_note FROM wms.adjustments WHERE id = @id", ("id", adjustmentId)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOperatorWithoutStockReadIsNotToldTheAvailableQuantity()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 5)]));
        var (_, operatorClient) = await SeedOperatorAsync(factory);
        using var _o = operatorClient;
        var task = await ReadAsync<TaskDto>(await NextRawAsync(operatorClient, s.WarehouseId));
        await AdjustmentTestSupport.PostedAsync(s.Manager, s, s.BinA, -8);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = s.BinA,
                toLocationId = destination,
                quantity = 5,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", NewKey());

        var response = await operatorClient.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.stock.insufficient", await CodeOfAsync(response));
        var body = await BodyAsync(response);
        Assert.Contains("locationCode", body, StringComparison.Ordinal);
        Assert.DoesNotContain("available", body, StringComparison.Ordinal);
    }
}
