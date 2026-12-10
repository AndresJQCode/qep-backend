using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Ai.Application;
using Qep.Testing;
using static Modules.Ai.IntegrationTests.AiApiHarness;

namespace Modules.Ai.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Ai deja sin filas lo de la empresa que se elimina y no toca nada de la otra. Cada empresa tiene un
/// agente publicado con su conexión, una prueba del playground que corre el bucle real contra la Messages API de mentira (trabajo,
/// llamada a herramienta y consumo), el copiloto prendido con un hilo respondido, y una sesión con su turno escrita como la escriben
/// las pruebas de actividad (la sesión nace de una conversación de Mensajería, que este proyecto no levanta).
/// </summary>
public sealed class AiTenantDataPurgerTests
{
    private static readonly string[] Permissions =
        [AiPermissions.AgentRead, AiPermissions.AgentManage, AiPermissions.CopilotManage, AiPermissions.CopilotUse];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoAiRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var anthropic = new FakeAnthropicMessagesHandler(AnthropicTestKey);
        using var factory = new QepApiFactory(connectionString, services => AgentPlaygroundApiTests.UseFakeAnthropic(services, anthropic));
        var tenant = Guid.Parse(TenantId);
        var witness = Guid.Parse(OtherTenantId);
        await SeedAsync(factory, anthropic, connectionString, TenantId, "100200300401");
        await SeedAsync(factory, anthropic, connectionString, OtherTenantId, "100200300402");
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "ai");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    private static async Task SeedAsync(
        QepApiFactory factory, FakeAnthropicMessagesHandler anthropic, string connectionString, string tenantId, string phoneNumberId)
    {
        await SeedTenantAsync(factory, tenantId: tenantId);
        await SeedAnthropicConnectionAsync(factory, tenantId);
        var whatsApp = await SeedWhatsAppConnectionAsync(factory, "Ventas", phoneNumberId, tenantId);
        using var client = CreateClient(factory, tenantId, Permissions);
        var agents = $"{AiUrl(tenantId)}/agents";

        // El agente publicado con su conexión, como AgentActivityApiTests.SeedAsync.
        var created = await SendAsync(client, HttpMethod.Post, agents, new { name = "Asesor virtual", source = new { kind = "blank" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agentId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var renamed = await SendAsync(client, HttpMethod.Put, $"{agents}/{agentId}", new { name = "Asesor virtual", connectionIds = new[] { whatsApp } }, ifMatch: 1);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var draft = await SendAsync(
            client,
            HttpMethod.Put,
            $"{agents}/{agentId}/draft",
            new
            {
                instructions = "Atiende las dudas de los clientes de la tienda de jabones.",
                tone = "friendly",
                greeting = (string?)null,
                faq = new[] { new { id = "envios", question = "¿Hacen envíos?", answer = "Sí, a todo el país." } },
                useQuickReplies = false,
                answerOnlyFromSources = true,
                tools = new { catalog = true, orderStatus = false, quotationDraft = false },
                handoff = new { destination = "unassigned", memberId = (Guid?)null, message = (string?)null, maxRepliesWithoutHuman = 20, maxConsecutiveFailures = 2 },
                trigger = "NewConversation",
                model = new { provider = "anthropic", id = "claude-sonnet-5-5" },
            },
            ifMatch: (await JsonAsync(renamed)).GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var published = await SendAsync(
            client, HttpMethod.Post, $"{agents}/{agentId}/publish", ifMatch: (await JsonAsync(draft)).GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var versionId = (await ScalarAsync<Guid>(
            connectionString, "SELECT id FROM ai.agent_versions WHERE agent_id = @id", ("id", agentId)));

        // Una prueba del playground: el worker corre el bucle con la herramienta y deja el trabajo, la llamada y el consumo.
        anthropic.Enqueue(FakeAnthropicMessagesHandler.ToolUse("toolu_01", "search_catalog", """{"query":"jabón de avena","limit":3}"""));
        anthropic.Enqueue(FakeAnthropicMessagesHandler.EndTurn("No encontré ese jabón, ¿te ayudo con otro?"));
        var opened = await SendAsync(client, HttpMethod.Post, $"{agents}/{agentId}/tests", new { customerId = (Guid?)null });
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var testUrl = $"{AiUrl(tenantId)}/tests/{(await JsonAsync(opened)).GetProperty("id").GetGuid()}";
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(client, HttpMethod.Post, $"{testUrl}/messages", new { text = "¿Tienen jabón de avena?" })).StatusCode);
        await WaitAsync(client, testUrl);

        // El copiloto prendido y un hilo respondido (CopilotHarness.EnableAsync y AskAndWaitAsync, con la empresa de la prueba).
        var settingsUrl = $"{AiUrl(tenantId)}/copilot/settings";
        var model = (await JsonAsync(await client.GetAsync(settingsUrl, Ct)))
            .GetProperty("models").GetProperty("providers")[0].GetProperty("models")[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(
            client, HttpMethod.Put, settingsUrl,
            new { enabled = true, provider = "anthropic", model, instructions = "", monthlyTokenBudget = (long?)null, retentionDays = 90 },
            ifMatch: 0)).StatusCode);
        anthropic.Enqueue(CopilotHarness.Answer("Vendiste lo mismo que el mes pasado."));
        var thread = await client.PostAsJsonAsync($"{AiUrl(tenantId)}/copilot/threads", new { text = "¿Cuánto vendimos en octubre?" }, Ct);
        Assert.Equal(HttpStatusCode.Created, thread.StatusCode);
        await WaitAsync(client, $"{AiUrl(tenantId)}/copilot/threads/{(await JsonAsync(thread)).GetProperty("id").GetGuid()}");

        // La sesión de una conversación con su turno, escrita como en AgentActivityApiTests.
        var tenant = Guid.Parse(tenantId);
        var sessionId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO ai.sessions (id, tenant_id, conversation_id, connection_id, agent_id, agent_version_id, status, next_seq, started_at, updated_at, ended_at)
            VALUES (@id, @tenant, gen_random_uuid(), @connection, @agent, @version, 'HandedOff', 3, @at, @at, @at)
            """,
            ("id", sessionId), ("tenant", tenant), ("connection", whatsApp), ("agent", agentId), ("version", versionId), ("at", now));
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO ai.model_jobs (id, tenant_id, session_id, up_to_seq, status, attempts, next_attempt_at, outcome, created_at, completed_at)
            VALUES (@id, @tenant, @session, 1, 'Done', 1, @at, 'replied', @at, @at)
            """,
            ("id", jobId), ("tenant", tenant), ("session", sessionId), ("at", now));
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO ai.turns (tenant_id, session_id, seq, role, message_id, job_id, sources, created_at)
            VALUES (@tenant, @session, 2, 'Agent', gen_random_uuid(), @job, '[]'::jsonb, @at)
            """,
            ("tenant", tenant), ("session", sessionId), ("job", jobId), ("at", now));
    }

    /// <summary>El worker corre en el host (tick de 1 s): se sondea como el frontend hasta que no quede respuesta pendiente.</summary>
    private static async Task WaitAsync(HttpClient client, string url)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var response = await client.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            if (!(await JsonAsync(response)).GetProperty("pending").GetBoolean())
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, $"{url} did not finish in 30 s.");
            await Task.Delay(200, Ct);
        }
    }
}
