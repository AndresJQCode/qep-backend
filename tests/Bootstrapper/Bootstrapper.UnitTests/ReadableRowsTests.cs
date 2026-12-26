using System.Text.Json;
using BuildingBlocks.Infrastructure;

namespace Bootstrapper.UnitTests;

/// <summary>La relectura de a una cuando un dato guardado no se puede leer (tarjeta 812). La consulta es el borde: hace de base de datos.</summary>
public sealed class ReadableRowsTests
{
    private readonly List<int[]> _queries = [];
    private readonly List<(int Id, string ExceptionType)> _unreadable = [];

    private Task<IReadOnlyList<string>> ReadAsync(
        int[] ids, Func<int, Exception?>? failureOf = null, CancellationToken? cancellationToken = null) =>
        ReadableRows.ReadAsync(
            ids,
            (batch, token) =>
            {
                token.ThrowIfCancellationRequested();
                _queries.Add(batch);
                var failure = batch.Select(id => failureOf?.Invoke(id)).FirstOrDefault(found => found is not null);
                return failure is null
                    ? Task.FromResult(batch.Select(id => $"row {id}").ToList())
                    : Task.FromException<List<string>>(failure);
            },
            (id, exceptionType) => _unreadable.Add((id, exceptionType)),
            cancellationToken ?? TestContext.Current.CancellationToken);

    [Fact]
    public async Task HealthyRowsAreReadInOneQuery()
    {
        var rows = await ReadAsync([1, 2, 3]);

        Assert.Equal(["row 1", "row 2", "row 3"], rows);
        Assert.Equal([1, 2, 3], Assert.Single(_queries));
        Assert.Empty(_unreadable);
    }

    // EF puede entregar el JsonException tal cual o envuelto.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableRowIsLeftOutAndReportedAndTheOthersAreReadOneByOne(bool wrapped)
    {
        Exception failure = new JsonException("bad data");
        if (wrapped)
        {
            failure = new InvalidOperationException("materialization", failure);
        }

        var rows = await ReadAsync([1, 2, 3], id => id == 2 ? failure : null);

        Assert.Equal(["row 1", "row 3"], rows);
        Assert.Equal([[1, 2, 3], [1], [2], [3]], _queries);
        Assert.Equal((2, nameof(JsonException)), Assert.Single(_unreadable));
    }

    [Fact]
    public async Task AFailureThatIsNotUnreadableDataGoesUp()
    {
        var failure = new TimeoutException("the database is down");

        var thrown = await Assert.ThrowsAsync<TimeoutException>(() => ReadAsync([1, 2], _ => failure));

        Assert.Same(failure, thrown);
        Assert.Single(_queries);
        Assert.Empty(_unreadable);
    }

    [Fact]
    public async Task ACancellationGoesUp()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync([1], cancellationToken: source.Token));

        Assert.Empty(_unreadable);
    }

    [Fact]
    public async Task WithoutIdsNothingIsQueried()
    {
        Assert.Empty(await ReadAsync([]));

        Assert.Empty(_queries);
    }
}
