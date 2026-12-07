using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>La propuesta ida y vuelta por Postgres (spec 2026-12-07 §7.1): los <c>jsonb</c>, el orden de los movimientos, el
/// aislamiento por tenant y bodega, y que aprobarla guarde las tareas de sus movimientos.</summary>
public sealed class RelocationProposalRepositoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RelocationProposal Draft(LedgerSetup s, Guid lot, DateTimeOffset now)
    {
        var owner = s.OwnerId;
        RelocationMove[] moves =
        [
            RelocationMove.Create(
                1, owner, Guid.CreateVersion7(), s.BinA, s.Receiving, "A", 7,
                [new RelocationMoveLine(lot, 2.5m), new RelocationMoveLine(null, 1m)], null, 12.34m),
            RelocationMove.Create(
                2, owner, Guid.CreateVersion7(), s.Receiving, s.BinA, "B", 3,
                [new RelocationMoveLine(null, 4m)], RelocationErrorCodes.Rejection.DestinationFull, -0.5m),
        ];

        return RelocationProposal.CreateDraft(
            Guid.CreateVersion7(), s.TenantId, s.WarehouseId, RelocationObjective.Balance, RelocationScope.ClassAB, 10,
            new RelocationRules(true, false), 3, 5, now.AddDays(-90), now, 12, "Dock",
            new RelocationMetrics(10.5m, 0.25m, null), new RelocationMetrics(8m, 0.2m, 50m), moves, Guid.CreateVersion7(), now);
    }

    [Fact]
    public async Task AnAiAssistedProposalRoundTrips()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var now = new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
        var metrics = new RelocationMetrics(null, null, null);
        var requestId = Guid.CreateVersion7();
        var proposal = RelocationProposal.CreateDraft(
            Guid.CreateVersion7(), s.TenantId, s.WarehouseId, RelocationObjective.LessTravel, RelocationScope.ClassA, 5,
            new RelocationRules(false, false), 1, 1, now.AddDays(-90), now, 0, "Dock", metrics, metrics, [], Guid.CreateVersion7(), now,
            new RelocationAiOrigin(requestId, ["Mueve la clase A.", "Revisa el pasillo 2."]));

        await using (var save = factory.Services.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<IRelocationProposalRepository>().Add(proposal);
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var stored = await read.ServiceProvider.GetRequiredService<IRelocationProposalRepository>()
            .FindUntrackedAsync(s.TenantId, s.WarehouseId, proposal.Id, Ct);

        Assert.Equal((RelocationOrigin.AiAssisted, (Guid?)requestId), (stored!.Origin, stored.AiRequestId));
        Assert.Equal(["Mueve la clase A.", "Revisa el pasillo 2."], stored.AiExplanation);
    }

    [Fact]
    public async Task AProposalRoundTripsAndApprovingStoresTheTaskOfEachValidMove()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // Postgres guarda microsegundos.
        var now = new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
        var proposal = Draft(s, Guid.CreateVersion7(), now);

        await using (var save = factory.Services.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<IRelocationProposalRepository>().Add(proposal);
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using (var read = factory.Services.CreateAsyncScope())
        {
            var repository = read.ServiceProvider.GetRequiredService<IRelocationProposalRepository>();
            var stored = await repository.FindUntrackedAsync(s.TenantId, s.WarehouseId, proposal.Id, Ct);

            Assert.NotNull(stored);
            Assert.Equal(
                (proposal.Status, proposal.Origin, proposal.Objective, proposal.Scope, proposal.MaxMoves, proposal.Rules),
                (stored.Status, stored.Origin, stored.Objective, stored.Scope, stored.MaxMoves, stored.Rules));
            Assert.Equal((proposal.Before, proposal.After), (stored.Before, stored.After));
            Assert.Equal(
                (3, 5L, 12, "Dock", 1, proposal.CreatedBy, now, now.AddHours(24), 1L),
                (stored.BasedOnProfileVersion, stored.LayoutVersion, stored.WindowDays, stored.TravelOrigin, stored.ValidCount,
                    stored.CreatedBy, stored.CreatedAt, stored.ExpiresAt, stored.Version));
            Assert.Equal([1, 2], stored.Moves.Select(move => move.Ordinal));
            Assert.Equal(proposal.Moves[0].Lines, stored.Moves[0].Lines);
            Assert.Equal(
                (3.5m, 12.34m, true, (string?)null), (stored.Moves[0].Units, stored.Moves[0].SavedMetersPerDay, stored.Moves[0].Valid, stored.Moves[0].Rejection));
            Assert.Equal("destination_full", stored.Moves[1].Rejection);

            // Otra bodega u otro tenant no la ven.
            Assert.Null(await repository.FindUntrackedAsync(s.TenantId, Guid.CreateVersion7(), proposal.Id, Ct));
            Assert.Null(await repository.FindAsync(Guid.CreateVersion7(), s.WarehouseId, proposal.Id, Ct));
        }

        var task = Guid.CreateVersion7();
        var approver = Guid.CreateVersion7();
        await using (var approve = factory.Services.CreateAsyncScope())
        {
            var tracked = await approve.ServiceProvider.GetRequiredService<IRelocationProposalRepository>()
                .FindAsync(s.TenantId, s.WarehouseId, proposal.Id, Ct);
            tracked!.Approve(approver, now.AddHours(1), new Dictionary<int, Guid> { [1] = task });
            await approve.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var after = factory.Services.CreateAsyncScope();
        var approved = await after.ServiceProvider.GetRequiredService<IRelocationProposalRepository>()
            .FindUntrackedAsync(s.TenantId, s.WarehouseId, proposal.Id, Ct);
        Assert.Equal(
            (RelocationProposalStatus.Approved, (Guid?)approver, 2L), (approved!.Status, approved.ResolvedBy, approved.Version));
        Assert.Equal([task, null], approved.Moves.Select(move => move.TaskId));
    }
}
