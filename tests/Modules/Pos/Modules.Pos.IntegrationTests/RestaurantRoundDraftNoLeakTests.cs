using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Ai.Application;
using Modules.Ai.Domain;
using Modules.Pos.Api;
using Qep.Testing;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantScene;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 980, CA-6: con el host en <c>Trace</c> y el adaptador y el análisis de IA reales, ni lo dictado ni lo que contesta el modelo
/// quedan en los logs, en el registro de intentos, en la auditoría, en el outbox ni en las fallas. Sólo son dobles el módulo, la cuenta
/// del proveedor y el modelo.
/// </summary>
public sealed class RestaurantRoundDraftNoLeakTests
{
    private const string Dictation = "Me regalas un SENTINEL-DICTADO";
    private const string Answer = "SENTINEL-RESPUESTA";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheDictationAndTheAnswerNeverAppearInLogs()
    {
        await using var database = await StartDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var model = new ScriptedModel();
        model.Arguments.Enqueue(
            $$"""{"items":[],"questions":[],"unmatched":[{"text":"{{Answer}}","quantity":1}]}""");
        model.Arguments.Enqueue($$"""{"items":[{"text":"{{Answer}}"}],"questions":[],"unmatched":[]}""");
        using var factory = new QepApiFactory(database.GetConnectionString())
        {
            ConfigureTestServices = services =>
            {
                services.PostConfigure<LoggerFilterOptions>(options =>
                {
                    options.Rules.Clear();
                    options.MinLevel = LogLevel.Trace;
                });
                services.AddSingleton<ILoggerProvider>(logs);
                services.AddSingleton<IAiModuleStatus>(new ModuleOn());
                services.AddSingleton<IAiProviderCredentials>(new ConnectedProviders());
                services.AddSingleton<IAiModelClientResolver>(model);
            },
        };
        var scene = await ArrangeSceneAsync(factory, database);
        Task<HttpResponseMessage> Draft() => scene.Manager.PostAsJsonAsync(
            $"{scene.Url}/checks/{scene.CheckId}/round-draft", new RoundDraftRequestBody(Dictation), Ct);

        var first = await Draft();
        var second = await Draft();

        // Sanidad: el dictado llegó al modelo, la respuesta llegó al mesero y el log de verdad se capturó.
        var body = await first.Content.ReadAsStringAsync(Ct);
        Assert.True(first.StatusCode == HttpStatusCode.OK, $"{first.StatusCode}: {body}");
        Assert.Contains(Answer, body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadGateway, second.StatusCode);
        Assert.All(model.Requests, request => Assert.Contains(Dictation, request.Messages[0].Text, StringComparison.Ordinal));
        Assert.Equal(2, model.Requests.Count);
        Assert.Contains(logs.Entries, entry => entry.Contains("AI analysis restaurant.round.draft", StringComparison.Ordinal));

        foreach (var needle in new[] { "SENTINEL-DICTADO", Answer })
        {
            Assert.False(
                logs.Entries.Any(entry => entry.Contains(needle, StringComparison.Ordinal)), $"A log line carries {needle}.");
            foreach (var table in new[]
            {
                "pos.round_draft_requests", "audit.entries", "platform.outbox_messages", "platform.request_failures",
            })
            {
                Assert.Equal(0, await CountAsync(
                    database, $"SELECT count(*) FROM {table} AS row WHERE row::text LIKE '%' || @needle || '%'",
                    ("needle", needle)));
            }
        }
    }

    private sealed class ModuleOn : IAiModuleStatus
    {
        public Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class ConnectedProviders : IAiProviderCredentials
    {
        private static readonly Guid ConnectionId = Guid.CreateVersion7();

        public Task<AiCredentialResolution> ResolveAsync(Guid tenantId, AiProvider provider, CancellationToken cancellationToken) =>
            Task.FromResult(AiCredentialResolution.Resolved(new AiCredential(ConnectionId, "test-key")));

        public Task<IReadOnlyList<AiProviderConnectionState>> DescribeAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AiProviderConnectionState>>(
                [.. AiProviders.All.Select(provider => new AiProviderConnectionState(provider, true, ConnectionId, "Active"))]);

        public Task MarkNeedsAttentionAsync(
            Guid tenantId, Guid connectionId, string failureCode, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ScriptedModel : IAiModelClientResolver, IAiModelClient
    {
        public ConcurrentQueue<string> Arguments { get; } = new();

        public List<AiModelRequest> Requests { get; } = [];

        public IAiModelClient For(AiProvider provider) => this;

        public Task<AiModelResponse> CompleteAsync(AiModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Assert.True(Arguments.TryDequeue(out var arguments));
            return Task.FromResult(new AiModelResponse(
                null, [new AiToolCall("toolu_1", "submit_analysis", arguments)], [], AiStopReason.ToolUse,
                new AiModelUsage(1200, 80, null, null), "claude-curated", "req_1"));
        }
    }
}
