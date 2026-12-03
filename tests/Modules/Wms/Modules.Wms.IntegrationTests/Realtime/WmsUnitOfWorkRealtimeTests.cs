using System.Collections.Concurrent;
using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>Spec 2026-11-28 §4.1: la unidad de trabajo real, sin hub: la instantánea sobrevive a un <c>FlushAsync</c> antes del commit y
/// una transacción que se deshace no publica ni escribe nada.</summary>
public sealed class WmsUnitOfWorkRealtimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class RecordingMemberPublisher : IRealtimeMemberPublisher
    {
        private readonly ConcurrentQueue<(Guid MemberId, string Kind, JsonElement Payload)> _published = new();

        public IReadOnlyList<(Guid MemberId, string Kind, JsonElement Payload)> Published => [.. _published];

        public Task PublishToMemberAsync(Guid tenantId, Guid memberId, string kind, object payload, CancellationToken cancellationToken)
        {
            _published.Enqueue((memberId, kind, JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web)));
            return Task.CompletedTask;
        }
    }

    private static void RecordMembers(IServiceCollection services)
    {
        services.RemoveAll<IRealtimeMemberPublisher>();
        services.AddSingleton<RecordingMemberPublisher>();
        services.AddSingleton<IRealtimeMemberPublisher>(provider => provider.GetRequiredService<RecordingMemberPublisher>());
    }

    [Fact]
    public async Task SnapshotSurvivesAFlushBeforeTheCommit()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordMembers);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var spy = factory.Services.GetRequiredService<RecordingMemberPublisher>();
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var tasks = scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>();

        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            // Nace planeada y asignada: todavía no es visible para el operario.
            var task = NewMove(s, s.BinA, destination, publish: false, assignTo: worker);
            tasks.Add(task);
            // Guarda sin commitear, como CreateMoveTask y ReportIncident: EF reinicia los valores originales de la tarea.
            await unitOfWork.FlushAsync(Ct);
            Assert.Empty(spy.Published);
            task.Publish(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            await unitOfWork.SaveChangesAsync(Ct);
        }

        // Una sola vez, y comparada con el estado de antes del primer guardado: no con el intermedio.
        var notice = Assert.Single(spy.Published);
        Assert.Equal((worker, "wmsTaskChanged"), (notice.MemberId, notice.Kind));
        Assert.Equal("Assigned", notice.Payload.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task RolledBackTransactionPublishesNothing()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordMembers);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var spy = factory.Services.GetRequiredService<RecordingMemberPublisher>();
        var task = NewMove(s, s.BinA, destination, assignTo: worker);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
            scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(task);

            await using (await unitOfWork.BeginTransactionAsync(Ct))
            {
                await unitOfWork.FlushAsync(Ct);
                // Se dispone sin guardar: la transacción se deshace.
            }
        }

        await Task.Delay(300, Ct);
        Assert.Empty(spy.Published);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE id = @id", ("id", task.Id)));
    }

    [Fact]
    public async Task DisposingTheTransactionWithoutSavingEmptiesThePendingNotices()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordMembers);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var spy = factory.Services.GetRequiredService<RecordingMemberPublisher>();
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = (Modules.Wms.Infrastructure.Persistence.WmsUnitOfWork)scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(NewMove(s, s.BinA, destination, assignTo: worker));

        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            await unitOfWork.FlushAsync(Ct);
            Assert.True(unitOfWork.HasPendingTaskNotices);
        }

        // Rollback: lo visto no se queda esperando al próximo commit del mismo scope.
        Assert.False(unitOfWork.HasPendingTaskNotices);
        await unitOfWork.SaveChangesAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.Empty(spy.Published);
    }

    [Fact]
    public async Task AFailedSaveEmptiesThePendingNotices()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordMembers);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = (Modules.Wms.Infrastructure.Persistence.WmsUnitOfWork)scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var loaded = await scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().GetAsync(s.TenantId, task.Id, Ct);
        Assert.NotNull(loaded);
        loaded.Assign(worker, Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        await ExecuteAsync(database, "UPDATE wms.tasks SET version = version + 1 WHERE id = @id", ("id", task.Id));

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => unitOfWork.SaveChangesAsync(Ct));

        Assert.False(unitOfWork.HasPendingTaskNotices);
    }

    [Fact]
    public async Task SweeperExpiringALeaseTellsTheClaimantButIsNoAssignment()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordMembers);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var spy = factory.Services.GetRequiredService<RecordingMemberPublisher>();
        var claimedAt = DateTimeOffset.UtcNow;
        var task = NewMove(s, s.BinA, destination, assignTo: worker, createdAt: claimedAt);
        task.Claim(worker, "device-1", claimedAt);
        await SaveAsync(factory, task);
        var liveBefore = spy.Published.Count;
        var bellBefore = await ScalarAsync<long>(database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.task.notice.v1'");
        var sweeper = factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<Modules.Wms.Infrastructure.Workers.TaskLeaseSweeper>().Single();

        // InProgress vuelve a Assigned con el mismo asignado: no es un «te asignaron». Desde el spec 2026-12-01 §6.2 el reclamante oye
        // «LeaseExpired» en vivo (la app ya no late para enterarse), sin entrada de la campana.
        Assert.Equal(1, await sweeper.RunOnceAsync(claimedAt.AddMinutes(16), Ct));

        Assert.Equal(
            [(worker, "LeaseExpired")],
            spy.Published.Skip(liveBefore).Select(value => (value.MemberId, value.Payload.GetProperty("kind").GetString())));
        Assert.Equal(
            bellBefore,
            await ScalarAsync<long>(database, "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.task.notice.v1'"));
    }
}
