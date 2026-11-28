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
}
