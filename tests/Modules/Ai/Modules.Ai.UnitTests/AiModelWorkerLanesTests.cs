using System.Collections.Concurrent;
using System.Threading.Channels;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Ai.Application;
using Modules.Ai.Domain;
using Modules.Ai.Infrastructure;
using Modules.Tenancy.Application;

namespace Modules.Ai.UnitTests;

/// <summary>
/// Tarjeta gXTzsqKn (caso 1): el worker de modelo corre carriles independientes. El borde es el cliente del modelo: un doble que deja a cada
/// llamada esperando una compuerta. Cada scope trae su propio mundo de dobles en memoria (como cada scope trae su DbContext en el host), de
/// modo que dos carriles nunca comparten una lista.
/// </summary>
public sealed class AiModelWorkerLanesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly Guid SessionId = Guid.CreateVersion7();

    [Fact]
    public async Task AJobWaitingOnTheModelDoesNotHoldBackAnotherTenantsJob()
    {
        var model = new GatedModel(blockFirstCallsOnly: 1);
        await using var host = new Host(model, parallelism: 2, jobs: 2);

        await host.StartAsync();

        // La primera llamada queda esperando al modelo; la segunda, de otra empresa, termina igual.
        await model.WaitForFinishedCallsAsync(1);
        Assert.Equal(1, model.InFlight);
        Assert.True(SpinWait.SpinUntil(() => host.JobsDone == 1, Wait));

        model.ReleaseAll();
        await model.WaitForFinishedCallsAsync(1);
        Assert.True(SpinWait.SpinUntil(() => host.JobsDone == 2, Wait));
    }

    [Fact]
    public async Task NeverRunsMoreJobsAtOnceThanModelParallelism()
    {
        var model = new GatedModel(blockFirstCallsOnly: int.MaxValue);
        await using var host = new Host(model, parallelism: 2, jobs: 5);

        await host.StartAsync();

        await model.WaitForStartedCallsAsync(2);
        // Ventana de espera de un resultado negativo: una tercera llamada abierta, de existir, aparece aquí.
        await model.AssertNoMoreCallsStartAsync(TimeSpan.FromMilliseconds(300));
        Assert.Equal(2, model.InFlight);

        model.ReleaseAll();
        await model.WaitForFinishedCallsAsync(5);
        Assert.Equal(2, model.MaxInFlight);
    }

    [Fact]
    public async Task AJobThatThrowsDoesNotStopItsLane()
    {
        var model = new GatedModel(blockFirstCallsOnly: 0, throwOnFirstCall: true);
        await using var host = new Host(model, parallelism: 1, jobs: 2);

        await host.StartAsync();

        await model.WaitForFinishedCallsAsync(2);
        Assert.True(SpinWait.SpinUntil(() => host.JobsDone == 1, Wait));
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly AiModelWorker _worker;
        private readonly ConcurrentQueue<ModelJob> _queue = new();
        private readonly List<ModelJob> _jobs = [];

        public Host(GatedModel model, int parallelism, int jobs)
        {
            for (var i = 0; i < jobs; i++)
            {
                var job = ModelJob.ForSession(Guid.CreateVersion7(), Guid.CreateVersion7(), SessionId, 1, Now, Now);
                _jobs.Add(job);
                _queue.Enqueue(job);
            }

            var services = new ServiceCollection();
            services.AddSingleton<IClock>(new AgentSessionProcessorTests.FixedClock(Now));
            services.AddSingleton<IAiModelJobs>(new SharedQueue(_queue));
            services.AddSingleton<ITenantDeletionState>(new AgentSessionProcessorTests.FakeDeletions());
            services.AddScoped(_ => NewWorld(model));
            _provider = services.BuildServiceProvider();
            _worker = new AiModelWorker(
                _provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new AiWorkerOptions { ModelParallelism = parallelism, BatchSize = 10 }),
                NullLogger<AiModelWorker>.Instance);
        }

        public int JobsDone => _jobs.Count(job => job.Status == ModelJobStatus.Done);

        public Task StartAsync() => _worker.StartAsync(TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await ((IHostedService)_worker).StopAsync(CancellationToken.None);
            _worker.Dispose();
            await _provider.DisposeAsync();
        }
    }

    /// <summary>Un procesador de sesiones con una sesión viva (misma id en todos los mundos) y el modelo compartido.</summary>
    private static AgentSessionJobProcessor NewWorld(GatedModel model)
    {
        var tenant = AgentSessionProcessorTests.Tenant;
        var connection = AgentSessionProcessorTests.Connection;
        var clock = new AgentSessionProcessorTests.FixedClock(Now);
        var config = AgentConfig.Default(new AgentModelRef("anthropic", "claude-opus-5-5")) with { Instructions = "Responde dudas." };
        var agent = Agent.Create(tenant, "Asesor virtual", config, Guid.CreateVersion7(), Now);
        agent.SetConnections([connection], Now);
        agent.Publish([], Guid.CreateVersion7(), Now);

        var sessions = new AgentSessionProcessorTests.FakeSessions { Serving = agent };
        var session = AgentSession.Open(SessionId, tenant, AgentSessionProcessorTests.Conversation, connection, agent.Id, agent.PublishedVersionId!.Value, Now.AddMinutes(-5));
        sessions.Turns.Add(session.AppendTurn(AgentTurnRoleKind.Customer, Guid.CreateVersion7(), null, [], false, Now.AddMinutes(-5)));
        sessions.Add(session);

        var conversations = new AgentSessionProcessorTests.FakeConversations
        {
            State = new AiConversationState("Open", null, "Active", "Agent", agent.Id, connection, "WhatsApp", null, null, false, true, TimeSpan.FromHours(20), 4096),
        };
        var credentials = new AgentSessionProcessorTests.FakeCredentials();
        credentials.Available.Add("anthropic");

        var limits = new AiRunLimits(16_000, TimeSpan.FromSeconds(120), 6, 8, 30, null);
        var runner = new AgentTurnRunner(
            new AgentSessionProcessorTests.SingleResolver(model), [], new AgentSessionProcessorTests.NoLedger(), credentials, limits, clock,
            NullLogger<AgentTurnRunner>.Instance);
        return new AgentSessionJobProcessor(
            new AgentSessionProcessorTests.FakeUnitOfWork(), sessions, new AgentSessionProcessorTests.FakeJobs(), conversations,
            new AgentSessionProcessorTests.FakeOutbound(), new AgentSessionProcessorTests.FakeModules(), credentials,
            new AgentSessionProcessorTests.EmptyCatalog(), new AgentSessionProcessorTests.NoQuickReplies(),
            new AgentSessionProcessorTests.UtcTenantClock(), new AgentPromptBuilder(limits), runner, clock,
            NullLogger<AgentSessionJobProcessor>.Instance, new AgentSessionProcessorTests.FakeAudit());
    }

    /// <summary>La cola compartida entre carriles: cada reclamo entrega un trabajo distinto, como <c>FOR UPDATE SKIP LOCKED</c>.</summary>
    private sealed class SharedQueue(ConcurrentQueue<ModelJob> queue) : IAiModelJobs
    {
        public void Add(ModelJob job) => throw new NotSupportedException();

        public Task<ModelJob?> ClaimAsync(DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken) =>
            Task.FromResult(queue.TryDequeue(out var job) ? job : null);

        public Task RetryHeldAsync(Guid jobId, DateTimeOffset retryAt, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>El modelo de mentira: las primeras <c>blockFirstCallsOnly</c> llamadas esperan una compuerta; el resto responde de inmediato.</summary>
    private sealed class GatedModel(int blockFirstCallsOnly, bool throwOnFirstCall = false) : IAiModelClient
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<bool> _started = Channel.CreateUnbounded<bool>();
        private readonly Channel<bool> _finished = Channel.CreateUnbounded<bool>();
        private int _calls;
        private int _inFlight;
        private int _maxInFlight;

        public int InFlight => Volatile.Read(ref _inFlight);

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public void ReleaseAll() => _gate.TrySetResult();

        public async Task WaitForStartedCallsAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await TakeAsync(_started, Wait), $"Only {i} model calls started.");
            }
        }

        public async Task AssertNoMoreCallsStartAsync(TimeSpan window) =>
            Assert.False(await TakeAsync(_started, window), "A model call started beyond the lanes.");

        public async Task WaitForFinishedCallsAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await TakeAsync(_finished, Wait), $"Only {i} model calls finished.");
            }
        }

        private static async Task<bool> TakeAsync(Channel<bool> channel, TimeSpan timeout)
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            source.CancelAfter(timeout);
            try
            {
                await channel.Reader.ReadAsync(source.Token);
                return true;
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        public async Task<AiModelResponse> CompleteAsync(AiModelRequest request, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            var now = Interlocked.Increment(ref _inFlight);
            int max;
            while ((max = Volatile.Read(ref _maxInFlight)) < now && Interlocked.CompareExchange(ref _maxInFlight, now, max) != max)
            {
            }

            _started.Writer.TryWrite(true);
            try
            {
                if (throwOnFirstCall && call == 1)
                {
                    throw new InvalidOperationException("The model client blew up.");
                }

                if (call <= blockFirstCallsOnly)
                {
                    await _gate.Task.WaitAsync(cancellationToken);
                }

                return new AiModelResponse(
                    "Claro.",
                    [new AiToolCall("final", AgentToolNames.SendReply, """{"text":"Claro.","sourceIds":[]}""")],
                    [],
                    AiStopReason.ToolUse,
                    new AiModelUsage(10, 5, null, null),
                    "claude-opus-5-5",
                    "req_1");
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
                _finished.Writer.TryWrite(true);
            }
        }
    }
}
