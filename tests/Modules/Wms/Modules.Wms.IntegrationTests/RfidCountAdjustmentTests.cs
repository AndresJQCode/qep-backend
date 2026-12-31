using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Incidents;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Los ajustes que propone un conteo por RFID (tarjeta 974).</summary>
public sealed class RfidCountAdjustmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Un conteo propone varios ajustes en una transacción: pedir los números de uno en uno sin guardar repetiría el mismo.
    [Fact]
    public async Task SeveralNumbersInOneTransactionAreConsecutive()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var saved = (await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 3m)]))).Number;
        var date = saved.Split('-')[1];
        var day = DateOnly.ParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture);
        await IncidentTestSupport.NumberAndSaveAsync(
            factory, s, number => IncidentTestSupport.NewIncident(s, number), day);

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);

        var adjustments = await scope.ServiceProvider.GetRequiredService<IAdjustmentRepository>()
            .NextNumbersAsync(s.TenantId, day, 3, Ct);
        var incidents = await scope.ServiceProvider.GetRequiredService<IIncidentRepository>()
            .NextNumbersAsync(s.TenantId, day, 3, Ct);

        Assert.Equal([$"ADJ-{date}-0002", $"ADJ-{date}-0003", $"ADJ-{date}-0004"], adjustments);
        Assert.Equal([$"NOV-{date}-0002", $"NOV-{date}-0003", $"NOV-{date}-0004"], incidents);
    }
}
