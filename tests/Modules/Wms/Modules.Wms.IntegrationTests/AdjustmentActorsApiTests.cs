using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-5: el ajuste guarda la membresía de quien propone, aprueba y rechaza (no el id de usuario) y la respuesta trae sus nombres
/// y el del dueño.</summary>
public sealed class AdjustmentActorsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProposingAndApprovingStoreTheMembershipAndNameTheActorsAndTheOwner()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var proposed = await AdjustmentTestSupport.ProposeAsync(
            s.Manager, AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 3)]));
        var approved = await ReadAsync(await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/adjustments/{proposed.Id}/approve", new { version = proposed.Version }, Ct));

        Assert.NotEqual(Guid.Parse(SubjectId), proposed.ProposedBy);
        Assert.Equal("Caller", proposed.ProposedByName);
        Assert.False(string.IsNullOrWhiteSpace(proposed.OwnerName));
        Assert.Null(proposed.ApprovedBy);
        Assert.Equal((proposed.ProposedBy, "Caller"), (approved.ApprovedBy!.Value, approved.ApprovedByName));
        Assert.Null(approved.RejectedBy);
    }

    [Fact]
    public async Task RejectingStoresTheMembershipAndNamesWhoRejected()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var proposed = await AdjustmentTestSupport.ProposeAsync(
            s.Manager, AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 3)]));

        var rejected = await ReadAsync(await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/adjustments/{proposed.Id}/reject", new { version = proposed.Version, note = "no corresponde" }, Ct));

        Assert.Equal((proposed.ProposedBy, "Caller"), (rejected.RejectedBy!.Value, rejected.RejectedByName));
    }

    private static async Task<AdjustmentDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdjustmentDto>(Ct))!;
    }
}
