using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class AssignRfidTagsHandlerTests
{
    private readonly RfidTagWorld _world = new();
    private readonly Guid _food;
    private readonly Guid _sand;
    private readonly Guid _salt;

    public AssignRfidTagsHandlerTests()
    {
        _food = _world.Variant("Cuido X", "20 kg", "CX-20");
        _sand = _world.Variant("Arena Y", "5 kg", "AY-5");
        _salt = _world.Variant("Sal Z", "1 kg", "SZ-1");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<RfidTagAssignmentDto> AssignAsync(Guid variantId, IReadOnlyList<string> epcs, bool reassign = false) =>
        new AssignRfidTagsHandler(
                _world, _world.Authorization(), new AssignRfidTagsValidator(), _world.Caller(), _world, _world, _world, _world,
                _world, _world)
            .HandleAsync(
                AssignRfidTagsCommand.From(RfidTagWorld.Tenant, new AssignRfidTagsRequest(variantId, epcs, reassign)), Ct);

    private static string[] Epcs(int count) => [.. Enumerable.Range(1, count).Select(number => $"E280{number:X4}")];

    [Fact]
    public async Task NewTagsAreAssignedWithWhoAndWhen()
    {
        var result = await AssignAsync(_food, Epcs(20));

        Assert.Equal((20, 0, 0), (result.Assigned, result.Unchanged, result.Conflicts.Count));
        Assert.Equal(20, _world.Tags.Count);
        Assert.All(_world.Tags, tag => Assert.Equal(
            (_food, RfidTagWorld.Member, _world.UtcNow), (tag.VariantId, tag.AssignedBy, tag.AssignedAt)));
        Assert.Equal(WmsPermissions.ReceiptPerform, _world.Permission);
        var audit = Assert.Single(_world.Audits);
        Assert.Equal(
            ("wms.rfid_tag.assigned", "wms.rfid_tag", _food.ToString()), (audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal("20", audit.Fields["count"]);
        Assert.Equal(string.Join(',', Epcs(20)), audit.Fields["epcs"]);
    }

    [Fact]
    public async Task ARepeatedEpcCountsOnce()
    {
        var result = await AssignAsync(_food, ["aaaa", "AAAA"]);

        Assert.Equal(1, result.Assigned);
        Assert.Equal("AAAA", Assert.Single(_world.Tags).Epc);
    }

    [Fact]
    public async Task TagsOfTheSameVariantAreUnchanged()
    {
        var author = Guid.CreateVersion7();
        var before = _world.UtcNow.AddDays(-3);
        var tag = _world.Tag("AAAA", _food, author, before);

        var result = await AssignAsync(_food, ["AAAA"]);

        Assert.Equal((0, 1, 0), (result.Assigned, result.Unchanged, result.Conflicts.Count));
        Assert.Equal((author, before), (tag.AssignedBy, tag.AssignedAt));
        Assert.Empty(_world.Audits);
        // Sin cambios también hay recibo: el reintento tiene que repetir esta respuesta.
        Assert.Same(result, Assert.Single(_world.Receipts));
    }

    [Fact]
    public async Task TagsOfAnotherVariantConflictAndTheRestAreSaved()
    {
        _world.Tag("AAAA", _food);
        var other = _world.Tag("BBBB", _sand);

        var result = await AssignAsync(_food, ["CCCC", "AAAA", "BBBB"]);

        Assert.Equal((1, 1), (result.Assigned, result.Unchanged));
        Assert.Equal(new RfidTagDto("BBBB", _sand, "Arena Y", "5 kg", "AY-5"), Assert.Single(result.Conflicts));
        Assert.Equal(_sand, other.VariantId);
        Assert.Equal(_food, _world.Tags.Single(tag => tag.Epc == "CCCC").VariantId);
    }

    [Fact]
    public async Task ATagTakenWhileWaitingForTheLockIsAConflict()
    {
        _world.WhileWaitingForTheLock = () => _world.Tag("AAAA", _sand);

        var result = await AssignAsync(_food, ["AAAA"]);

        Assert.Equal(0, result.Assigned);
        Assert.Equal(new RfidTagDto("AAAA", _sand, "Arena Y", "5 kg", "AY-5"), Assert.Single(result.Conflicts));
        Assert.Equal(_sand, Assert.Single(_world.Tags).VariantId);
    }

    [Fact]
    public async Task ReassignMovesThemAndLeavesNoConflicts()
    {
        var moved = _world.Tag("BBBB", _sand);

        var result = await AssignAsync(_food, ["CCCC", "BBBB"], reassign: true);

        Assert.Equal((2, 0, 0), (result.Assigned, result.Unchanged, result.Conflicts.Count));
        Assert.Equal((_food, RfidTagWorld.Member, _world.UtcNow), (moved.VariantId, moved.AssignedBy, moved.AssignedAt));
    }

    [Fact]
    public async Task ATagOfAVariantGoneFromTheCatalogIsFree()
    {
        var gone = Guid.CreateVersion7();
        var tag = _world.Tag("BBBB", gone);

        var result = await AssignAsync(_food, ["BBBB"]);

        Assert.Equal((1, 0), (result.Assigned, result.Conflicts.Count));
        Assert.Equal(_food, tag.VariantId);
        var audit = Assert.Single(_world.Audits);
        Assert.Equal("wms.rfid_tag.reassigned", audit.Action);
        Assert.Equal(gone.ToString(), audit.Fields["previousVariantId"]);
    }

    [Fact]
    public async Task TheAuditNamesEachPreviousVariant()
    {
        _world.Tag("AAAA", _sand);
        _world.Tag("BBBB", _salt);

        await AssignAsync(_food, ["AAAA", "BBBB", "CCCC"], reassign: true);

        var assigned = Assert.Single(_world.Audits, audit => audit.Action == "wms.rfid_tag.assigned");
        Assert.Equal(("CCCC", "1"), (assigned.Fields["epcs"], assigned.Fields["count"]));
        Assert.False(assigned.Fields.ContainsKey("previousVariantId"));
        var reassigned = _world.Audits
            .Where(audit => audit.Action == "wms.rfid_tag.reassigned")
            .Select(audit => (audit.ResourceId, audit.Fields["variantId"], audit.Fields["previousVariantId"], audit.Fields["epcs"]));
        Assert.Equal(
            [
                (_food.ToString(), _food.ToString(), _sand.ToString(), "AAAA"),
                (_food.ToString(), _food.ToString(), _salt.ToString(), "BBBB"),
            ],
            reassigned);
    }

    [Fact]
    public async Task AnUnknownVariantIsRejectedBeforeWriting()
    {
        var rejected = await Assert.ThrowsAsync<WmsDomainException>(() => AssignAsync(Guid.CreateVersion7(), ["AAAA"]));

        Assert.Equal("wms.profile.variant_unknown", rejected.Code);
        Assert.Empty(_world.Tags);
    }

    [Fact]
    public async Task WithoutReceiptPerformItIsDenied()
    {
        _world.Denied = true;

        await Assert.ThrowsAsync<RequestForbiddenException>(() => AssignAsync(_food, ["AAAA"]));
        Assert.Empty(_world.Tags);
    }

    [Fact]
    public async Task WithoutAMembershipItIsDenied()
    {
        _world.HasMembership = false;

        await Assert.ThrowsAsync<RequestForbiddenException>(() => AssignAsync(_food, ["AAAA"]));
        Assert.Empty(_world.Tags);
    }
}
