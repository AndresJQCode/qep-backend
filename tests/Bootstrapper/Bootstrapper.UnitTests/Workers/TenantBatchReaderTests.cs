using BuildingBlocks.Application;

namespace Bootstrapper.UnitTests.Workers;

/// <summary>La lectura por lote de varias empresas (tarjeta 716): las bloqueadas salen antes de llenar el lote y no tapan a las demás.</summary>
public sealed class TenantBatchReaderTests
{
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");
    private static readonly Guid D = Guid.Parse("00000000-0000-0000-0000-00000000000d");
    private static readonly Guid O = Guid.Parse("00000000-0000-0000-0000-0000000000f0");

    private readonly HashSet<Guid> _blocked = [];
    private readonly List<TenantBatch> _reads = [];

    [Fact]
    public async Task AFullPageOfABlockedTenantDoesNotHideTheOthers()
    {
        _blocked.Add(B);
        Row[] rows = [new(B, 1), new(B, 2), new(O, 3), new(O, 4), new(O, 5)];

        var page = await ReadAsync(rows, 2);

        Assert.Equal([3, 4], page.Select(row => row.Number));
    }

    [Fact]
    public async Task SeveralBlockedTenantsInARowAreAllSkipped()
    {
        _blocked.UnionWith([B, C, D]);
        Row[] rows = [new(B, 1), new(B, 2), new(C, 3), new(C, 4), new(D, 5), new(D, 6), new(O, 7), new(O, 8)];

        var page = await ReadAsync(rows, 2);

        Assert.Equal([7, 8], page.Select(row => row.Number));
    }

    [Fact]
    public async Task APageThatIsNotFullLeavesTheBlockedRowsOut()
    {
        _blocked.Add(B);
        Row[] rows = [new(B, 1), new(O, 2)];

        var page = await ReadAsync(rows, 5);

        Assert.Equal([2], page.Select(row => row.Number));
    }

    [Fact]
    public async Task WhenEveryTenantIsBlockedNothingIsReturned()
    {
        _blocked.UnionWith([B, C]);
        Row[] rows = [new(B, 1), new(B, 2), new(C, 3), new(C, 4)];

        Assert.Empty(await ReadAsync(rows, 2));
    }

    [Fact]
    public async Task EveryReadGetsTheSameTake()
    {
        _blocked.UnionWith([B, C]);
        Row[] rows = [new(B, 1), new(B, 2), new(C, 3), new(C, 4), new(O, 5)];

        await ReadAsync(rows, 2);

        Assert.True(_reads.Count > 1);
        Assert.All(_reads, batch => Assert.Equal(2, batch.Take));
    }

    [Fact]
    public async Task AFailingQuestionStopsTheRead()
    {
        Row[] rows = [new(O, 1)];
        var boom = new InvalidOperationException("boom");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => TenantBatchReader.ReadRunnableAsync(
            5, (batch, _) => Page(rows, batch), row => row.TenantId, (_, _) => Task.FromException<bool>(boom),
            TestContext.Current.CancellationToken));

        Assert.Same(boom, thrown);
    }

    [Fact]
    public async Task ABlockedTenantIsAskedAgainOnTheNextCall()
    {
        Row[] rows = [new(B, 1), new(O, 2)];
        _blocked.Add(B);
        var first = await ReadAsync(rows, 5);
        _blocked.Remove(B);

        var second = await ReadAsync(rows, 5);

        Assert.Equal([2], first.Select(row => row.Number));
        Assert.Equal([1, 2], second.Select(row => row.Number));
    }

    [Fact]
    public async Task ATakeThatIsNotPositiveIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ReadAsync([], 0));
    }

    private Task<IReadOnlyList<Row>> ReadAsync(Row[] rows, int take) =>
        TenantBatchReader.ReadRunnableAsync(
            take,
            (batch, _) =>
            {
                _reads.Add(batch);
                return Page(rows, batch);
            },
            row => row.TenantId,
            (tenantId, _) => Task.FromResult(!_blocked.Contains(tenantId)),
            TestContext.Current.CancellationToken);

    private static Task<IReadOnlyList<Row>> Page(Row[] rows, TenantBatch batch) =>
        Task.FromResult<IReadOnlyList<Row>>(rows.Where(row => !batch.ExcludedTenants.Contains(row.TenantId)).Take(batch.Take).ToList());

    private sealed record Row(Guid TenantId, int Number);
}
