using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.ApiAccess.Application;
using Modules.ApiAccess.Domain;
using Modules.Messaging.Application;
using Qep.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-11 (<c>detail</c> genérico en los 500), criterios 1, 2, 3 y 7 por HTTP real y contra la base: una falla que no es
/// nuestra (el texto de Npgsql) no llega al cliente, y la fila de <c>platform.request_failures</c> la guarda entera. Deja la
/// evidencia en <c>TestResults/evidencia/Api_500_detalle_generico.json</c>.
/// </summary>
public sealed class ServerErrorDetailApiTests
{
    private const string NpgsqlLikeMessage =
        "23505: duplicate key value violates unique constraint \"ix_sentinel_secret\" on table \"platform.sentinel\"";

    private const string UnexpectedDetail = "Ocurrió un error inesperado en el servidor. Intenta de nuevo en unos minutos.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnUnexpectedFailureAnswersAFixedDetailAndKeepsTheMessageInTheFailureLog()
    {
        // Host propio, fuera del pool: la prueba deriva el host (WithWebHostBuilder) para sustituir IApiKeyRepository, y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var seeding = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(seeding);
        await EnableDeveloperAsync(connectionString, tenant.TenantId);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        using var failing = seeding.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var descriptor = services.Single(item => item.ServiceType == typeof(IApiKeyRepository));
            services.Remove(descriptor);
            services.AddScoped<IApiKeyRepository>(provider => new CountActiveThrowsRepository(
                (IApiKeyRepository)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!)));
        }));
        using var admin = CreateClient(
            failing, tenant.OwnerUserId, tenant.TenantId,
            ApiAccessPermissions.ApiKeyManage, MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage);
        var path = $"/api/v1/tenants/{tenant.TenantId}/api-keys";
        var body = new { name = "ERP Contable", scopes = new[] { MessagingScopes.TemplatesSend }, connectionIds = (Guid[]?)null, expiresAt = (DateTimeOffset?)null };
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };

        using var response = await admin.SendAsync(request, Ct);

        await ApiEvidence.WriteAsync("Api_500_detalle_generico.json", request, body, response);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var problem = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("server.unexpected", problem.GetProperty("code").GetString());
        Assert.Equal(UnexpectedDetail, problem.GetProperty("detail").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        Assert.DoesNotContain("ix_sentinel_secret", text, StringComparison.Ordinal);

        Assert.Equal(1L, await EventuallyAsync(() => CountAsync(
            connectionString,
            "SELECT count(*) FROM platform.request_failures WHERE path = @path AND status_code = 500",
            ("path", path)), count => count >= 1));
        Assert.Equal(
            1L,
            await CountAsync(
                connectionString,
                "SELECT count(*) FROM platform.request_failures WHERE path = @path AND status_code = 500 AND message LIKE '%ix_sentinel_secret%' AND detail LIKE '%InvalidOperationException%'",
                ("path", path)));
    }

    private static async Task<long> EventuallyAsync(Func<Task<long>> read, Func<long, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        var value = await read();
        while (!done(value) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            value = await read();
        }

        return value;
    }

    private sealed class CountActiveThrowsRepository(IApiKeyRepository inner) : IApiKeyRepository
    {
        public void Add(ApiKey key) => inner.Add(key);

        public Task<ApiKey?> FindAsync(Guid tenantId, ApiKeyId id, CancellationToken cancellationToken) =>
            inner.FindAsync(tenantId, id, cancellationToken);

        public Task<IReadOnlyList<ApiKey>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            inner.ListAsync(tenantId, cancellationToken);

        public Task<int> CountActiveAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(NpgsqlLikeMessage);

        public Task<ApiKey?> FindByPrefixAsync(string keyPrefix, CancellationToken cancellationToken) =>
            inner.FindByPrefixAsync(keyPrefix, cancellationToken);

        public Task TouchLastUsedAsync(ApiKeyId id, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.TouchLastUsedAsync(id, now, cancellationToken);
    }
}
