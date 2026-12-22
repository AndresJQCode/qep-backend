using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;

namespace Bootstrapper.UnitTests.Workers;

/// <summary>El recorrido por tenant de los workers periódicos (tarjeta 594): las dos guardas se aplican siempre, salvo una exención con
/// motivo, y el fallo de un tenant no corta a los demás.</summary>
public sealed class TenantSweepTests
{
    private const string ModuleKey = "projects";

    private static readonly Guid TenantA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    [Fact]
    public async Task ATenantBeingDeletedIsSkipped()
    {
        var world = new World { Deleted = { TenantA } };

        var total = await world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey));

        Assert.Equal([TenantB], world.Worked);
        Assert.Equal(1, total);
        // La eliminación se pregunta primero: del tenant que se elimina no se llega a preguntar por el módulo.
        Assert.Equal(
            [$"deletion:{TenantA}", $"deletion:{TenantB}", $"module:{TenantB}:{ModuleKey}"],
            world.Questions);
    }

    [Fact]
    public async Task ATenantWithTheModuleOffIsSkipped()
    {
        var world = new World { ModuleOff = { TenantA } };

        var total = await world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey));

        Assert.Equal([TenantB], world.Worked);
        Assert.Equal(1, total);
    }

    [Fact]
    public async Task TheWorkRunsInTheScopeWhereTheGuardsAsked()
    {
        var world = new World();

        await world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey));

        Assert.Equal(2, world.GuardsOfTheWork.Count);
        Assert.All(world.GuardsOfTheWork, pair => Assert.Same(pair.Asked, pair.Worked));
        Assert.NotSame(world.GuardsOfTheWork[0].Asked, world.GuardsOfTheWork[1].Asked);
    }

    [Fact]
    public async Task TheTotalIsTheSumOfWhatTheWorkReturns()
    {
        var world = new World { Returns = tenant => tenant == TenantA ? 3 : 4 };

        Assert.Equal(7, await world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey)));
    }

    public enum Failure
    {
        TheWorkThrows,
        TheWorkIsCancelledByAnotherCause,
        TheDeletionGuardThrows,
        TheModuleGuardThrows,
    }

    [Theory]
    [InlineData(Failure.TheWorkThrows)]
    [InlineData(Failure.TheWorkIsCancelledByAnotherCause)]
    [InlineData(Failure.TheDeletionGuardThrows)]
    [InlineData(Failure.TheModuleGuardThrows)]
    public async Task AFailingTenantIsReportedAndTheOthersRun(Failure failure)
    {
        Exception boom = failure == Failure.TheWorkIsCancelledByAnotherCause
            ? new TaskCanceledException("the HTTP call timed out")
            : new InvalidOperationException("boom");
        var world = new World();
        switch (failure)
        {
            case Failure.TheWorkThrows or Failure.TheWorkIsCancelledByAnotherCause:
                world.WorkFailure = tenant => tenant == TenantA ? boom : null;
                break;
            case Failure.TheDeletionGuardThrows:
                world.DeletionFailure = tenant => tenant == TenantA ? boom : null;
                break;
            case Failure.TheModuleGuardThrows:
                world.ModuleFailure = tenant => tenant == TenantA ? boom : null;
                break;
        }

        var total = await world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey));

        var failed = Assert.Single(world.Failed);
        Assert.Equal(TenantA, failed.TenantId);
        Assert.Same(boom, failed.Exception);
        Assert.Equal([TenantB], world.Worked.Where(tenant => tenant == TenantB));
        Assert.Equal(1, total);
    }

    [Fact]
    public async Task StoppingThePassPropagates()
    {
        using var stop = new CancellationTokenSource();
        var world = new World { OnWork = _ => stop.Cancel() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => world.SweepAsync([TenantA, TenantB], TenantSweepGuards.ForModule(ModuleKey), stop.Token));

        Assert.Empty(world.Failed);
        Assert.DoesNotContain(TenantB, world.Worked);
    }

    [Fact]
    public void AModuleKeyIsRequired()
    {
        Assert.Throws<ArgumentException>(() => TenantSweepGuards.ForModule(" "));
    }

    private sealed class World
    {
        public HashSet<Guid> Deleted { get; } = [];

        public HashSet<Guid> ModuleOff { get; } = [];

        public Func<Guid, int> Returns { get; set; } = _ => 1;

        public Func<Guid, Exception?> WorkFailure { get; set; } = _ => null;

        public Func<Guid, Exception?> DeletionFailure { get; set; } = _ => null;

        public Func<Guid, Exception?> ModuleFailure { get; set; } = _ => null;

        public Action<Guid> OnWork { get; set; } = _ => { };

        public List<string> Questions { get; } = [];

        public List<Guid> Worked { get; } = [];

        public List<(Guid TenantId, Exception Exception)> Failed { get; } = [];

        public Dictionary<Guid, ITenantWorkGuard> AskedBy { get; } = [];

        public List<(ITenantWorkGuard Asked, ITenantWorkGuard Worked)> GuardsOfTheWork { get; } = [];

        public async Task<int> SweepAsync(Guid[] tenants, TenantSweepGuards guards, CancellationToken? cancellationToken = null)
        {
            await using var provider = new ServiceCollection()
                .AddScoped<ITenantWorkGuard>(_ => new FakeGuard(this))
                .BuildServiceProvider();
            return await TenantSweep.RunAsync(
                provider.GetRequiredService<IServiceScopeFactory>(),
                tenants,
                tenant => tenant,
                guards,
                (services, tenant, token) =>
                {
                    OnWork(tenant);
                    token.ThrowIfCancellationRequested();
                    if (WorkFailure(tenant) is { } failure)
                    {
                        throw failure;
                    }

                    Worked.Add(tenant);
                    GuardsOfTheWork.Add((AskedBy[tenant], services.GetRequiredService<ITenantWorkGuard>()));
                    return Task.FromResult(Returns(tenant));
                },
                (tenant, exception) => Failed.Add((tenant, exception)),
                cancellationToken ?? TestContext.Current.CancellationToken);
        }
    }

    private sealed class FakeGuard(World world) : ITenantWorkGuard
    {
        public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            world.Questions.Add($"deletion:{tenantId}");
            world.AskedBy[tenantId] = this;
            if (world.DeletionFailure(tenantId) is { } failure)
            {
                throw failure;
            }

            return Task.FromResult(world.Deleted.Contains(tenantId));
        }

        public Task<bool> IsModuleEnabledAsync(Guid tenantId, string moduleKey, CancellationToken cancellationToken)
        {
            world.Questions.Add($"module:{tenantId}:{moduleKey}");
            if (world.ModuleFailure(tenantId) is { } failure)
            {
                throw failure;
            }

            return Task.FromResult(!world.ModuleOff.Contains(tenantId));
        }
    }
}
