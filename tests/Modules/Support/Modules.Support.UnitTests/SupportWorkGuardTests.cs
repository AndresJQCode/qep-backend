using BuildingBlocks.Application;
using Modules.Support.Application;

namespace Modules.Support.UnitTests;

/// <summary>Tarjeta 623: las guardas de los workers de Soporte y la lectura que salta las empresas bloqueadas antes de llenar el lote.</summary>
public sealed class SupportWorkGuardTests
{
    private static readonly Guid Blocked = Guid.Parse("0193a000-0000-7000-8000-00000000b001");
    private static readonly Guid Other = Guid.Parse("0193a000-0000-7000-8000-00000000b002");

    private readonly FakeGuard _guard = new();

    [Fact]
    public async Task ATenantBeingDeletedCannotRun()
    {
        _guard.Deleted.Add(Blocked);

        Assert.False(await new SupportWorkGuard(_guard).CanRunAsync(Blocked, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATenantWithSupportOffCannotRun()
    {
        _guard.ModuleOff.Add((Blocked, "support"));

        Assert.False(await new SupportWorkGuard(_guard).CanRunAsync(Blocked, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnyOtherTenantCanRun()
    {
        _guard.Deleted.Add(Blocked);
        _guard.ModuleOff.Add((Blocked, "support"));
        _guard.ModuleOff.Add((Other, "messaging"));

        Assert.True(await new SupportWorkGuard(_guard).CanRunAsync(Other, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFullPageOfABlockedTenantDoesNotHideTheOthers()
    {
        _guard.ModuleOff.Add((Blocked, "support"));
        Row[] rows = [new(Blocked, 1), new(Blocked, 2), new(Other, 3), new(Other, 4), new(Other, 5)];

        var page = await new SupportWorkGuard(_guard).ListRunnableAsync(
            2, excluded => Read(rows, excluded, 2), row => row.TenantId, TestContext.Current.CancellationToken);

        Assert.Equal([3, 4], page.Select(row => row.Number));
    }

    [Fact]
    public async Task APageThatIsNotFullLeavesTheBlockedRowsOut()
    {
        _guard.Deleted.Add(Blocked);
        Row[] rows = [new(Blocked, 1), new(Other, 2)];

        var page = await new SupportWorkGuard(_guard).ListRunnableAsync(
            5, excluded => Read(rows, excluded, 5), row => row.TenantId, TestContext.Current.CancellationToken);

        Assert.Equal([2], page.Select(row => row.Number));
    }

    private static Task<IReadOnlyList<Row>> Read(Row[] rows, IReadOnlyCollection<Guid> excluded, int take) =>
        Task.FromResult<IReadOnlyList<Row>>(rows.Where(row => !excluded.Contains(row.TenantId)).Take(take).ToList());

    private sealed record Row(Guid TenantId, int Number);

    private sealed class FakeGuard : ITenantWorkGuard
    {
        public HashSet<Guid> Deleted { get; } = [];

        public HashSet<(Guid, string)> ModuleOff { get; } = [];

        public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Deleted.Contains(tenantId));

        public Task<bool> IsModuleEnabledAsync(Guid tenantId, string moduleKey, CancellationToken cancellationToken) =>
            Task.FromResult(!ModuleOff.Contains((tenantId, moduleKey)));
    }
}
