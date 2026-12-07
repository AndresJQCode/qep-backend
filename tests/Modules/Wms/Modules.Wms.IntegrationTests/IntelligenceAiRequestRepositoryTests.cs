using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El registro de la IA ida y vuelta por Postgres (spec 2026-12-07 de la reubicación asistida por IA, §7): los
/// <c>CHECK</c> admiten lo que el dominio arma, y todo va por tenant.</summary>
public sealed class IntelligenceAiRequestRepositoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Postgres guarda microsegundos.
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static IntelligenceAiRequest Start(
        LedgerSetup s, Guid member, DateTimeOffset at, IntelligenceAiKind kind = IntelligenceAiKind.Recommendation,
        string? question = null, Guid? proposalId = null) =>
        IntelligenceAiRequest.Start(Guid.CreateVersion7(), s.TenantId, s.WarehouseId, kind, member, question, proposalId, at);

    private static async Task SaveAsync(QepApiFactory factory, params IntelligenceAiRequest[] requests)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>();
        foreach (var request in requests)
        {
            repository.Add(request);
        }

        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ARequestRoundTripsWithItsAnswer()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var question = Start(s, Guid.CreateVersion7(), Now, IntelligenceAiKind.Question, question: "¿Cómo va la bodega?");
        var explanation = Start(s, Guid.CreateVersion7(), Now, IntelligenceAiKind.Explanation, proposalId: Guid.CreateVersion7());
        await SaveAsync(factory, question, explanation);

        // El runner completa la fila rastreada en otra unidad de trabajo.
        await using (var complete = factory.Services.CreateAsyncScope())
        {
            var repository = complete.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>();
            var tracked = await repository.FindAsync(s.TenantId, s.WarehouseId, question.Id, tracked: true, Ct);
            tracked!.Complete(
                IntelligenceAiStatus.Ok, """{"answer":["Va bien."]}""", null, "anthropic", "claude-x", 1200, 90, Now.AddSeconds(4));
            await complete.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var reader = read.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>();
        var stored = await reader.FindAsync(s.TenantId, s.WarehouseId, question.Id, tracked: false, Ct);

        Assert.NotNull(stored);
        Assert.Equal(
            (IntelligenceAiKind.Question, IntelligenceAiStatus.Ok, question.MemberId, "¿Cómo va la bodega?", (Guid?)null),
            (stored.Kind, stored.Status, stored.MemberId, stored.Question, stored.ProposalId));
        Assert.Equal(
            ("anthropic", "claude-x", (long?)1200, (long?)90, Now, (DateTimeOffset?)Now.AddSeconds(4)),
            (stored.Provider, stored.Model, stored.InputTokens, stored.OutputTokens, stored.CreatedAt, stored.CompletedAt));
        using var answer = JsonDocument.Parse(stored.Answer!);
        Assert.Equal("Va bien.", answer.RootElement.GetProperty("answer")[0].GetString());

        var pending = await reader.FindAsync(s.TenantId, s.WarehouseId, explanation.Id, tracked: false, Ct);
        Assert.Equal(
            (IntelligenceAiStatus.Pending, explanation.ProposalId, (string?)null, (DateTimeOffset?)null),
            (pending!.Status, pending.ProposalId, pending.Answer, pending.CompletedAt));

        // Otra bodega u otro tenant no la ven.
        Assert.Null(await reader.FindAsync(s.TenantId, Guid.CreateVersion7(), question.Id, tracked: false, Ct));
        Assert.Null(await reader.FindAsync(Guid.CreateVersion7(), s.WarehouseId, question.Id, tracked: true, Ct));
    }

    [Fact]
    public async Task MemberTimesAreOfThatTenantAndMemberOnly()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var member = Guid.CreateVersion7();
        await SaveAsync(
            factory,
            Start(s, member, Now.AddMinutes(-1)),
            Start(s, member, Now.AddHours(-23)),
            Start(s, member, Now.AddHours(-25)),
            Start(s, Guid.CreateVersion7(), Now.AddMinutes(-2)));

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>();
        var times = await repository.ListMemberTimesAsync(s.TenantId, member, Now.AddHours(-24), Ct);

        Assert.Equal([Now.AddHours(-23), Now.AddMinutes(-1)], times.Order());
        Assert.Empty(await repository.ListMemberTimesAsync(Guid.CreateVersion7(), member, Now.AddHours(-24), Ct));
    }

    [Fact]
    public async Task TheLogIsNewestFirstAndPagesByKeyset()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var member = Guid.CreateVersion7();
        // Dos con el mismo instante: el id desempata y ninguna se salta ni se repite entre páginas.
        IntelligenceAiRequest[] requests =
        [
            Start(s, member, Now.AddMinutes(-3)),
            Start(s, member, Now.AddMinutes(-2)),
            Start(s, member, Now.AddMinutes(-2)),
            Start(s, member, Now.AddMinutes(-1)),
        ];
        await SaveAsync(factory, requests);

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>();
        var first = await repository.ListAsync(s.TenantId, s.WarehouseId, null, 2, Ct);
        var cursor = new IntelligenceAiCursor(first[^1].CreatedAt, first[^1].Id);
        var second = await repository.ListAsync(s.TenantId, s.WarehouseId, cursor, 10, Ct);

        Assert.Equal(requests[3].Id, first[0].Id);
        Assert.Equal(requests[0].Id, second[^1].Id);
        Assert.Equal(2, second.Count);
        Assert.Equal(
            requests.Select(request => request.Id).Order(),
            first.Concat(second).Select(request => request.Id).Order());
        Assert.Empty(await repository.ListAsync(s.TenantId, Guid.CreateVersion7(), null, 10, Ct));
        Assert.Empty(await repository.ListAsync(Guid.CreateVersion7(), s.WarehouseId, null, 10, Ct));
    }
}
