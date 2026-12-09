using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Spec 2026-12-08: las rutas de eliminación de una empresa, con el stub de desarrollo y el operador simulado.</summary>
public sealed class TenantDeletionApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] DeletePermissions =
        ["operator.tenants.read", "operator.tenants.manage", "operator.tenants.delete"];

    [Fact]
    public async Task ThePreviewReturnsEveryCountAndTellsApartTheAccounts()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (otherTenantId, _) = await RegisterAsync(factory);
        var removedElsewhereToo = Guid.CreateVersion7();
        await AddMembershipsAsync(
            factory,
            (ownerId, otherTenantId, Removed: false),                // viva aquí y allá: pierde acceso
            (Guid.CreateVersion7(), tenantId, Removed: false),       // sólo aquí: se borra
            (Guid.CreateVersion7(), tenantId, Removed: true),        // quitada aquí y en ningún otro lado: se borra
            (removedElsewhereToo, tenantId, Removed: true),          // quitada aquí, viva allá: ni una cosa ni la otra
            (removedElsewhereToo, otherTenantId, Removed: false));
        using var client = Client(factory);

        var preview = await client.GetFromJsonAsync<JsonElement>(
            Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken);

        var counts = preview.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetInt32());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["invoices"] = 0, ["orders"] = 0, ["payments"] = 0, ["payrollPeriods"] = 0, ["customers"] = 0, ["products"] = 0,
                ["quotations"] = 0, ["conversations"] = 0, ["files"] = 0, ["accountsDeleted"] = 2, ["accountsLosingAccess"] = 1,
            },
            counts);
    }

    [Fact]
    public async Task RequestingTheDeletionLeavesItRunningAndRefusesASecondOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);

        await AssertProblemAsync(await DeleteAsync(client, tenantId, null, slug),
            (HttpStatusCode)428, "precondition.if_match_required");
        await AssertProblemAsync(await DeleteAsync(client, tenantId, "\"1\"", slug),
            HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        var wrongSlug = await DeleteAsync(client, tenantId, "\"2\"", "otra");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongSlug.StatusCode);
        var problem = await wrongSlug.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("confirmationSlug", out _));

        var accepted = await DeleteAsync(client, tenantId, "\"2\"", slug);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var detail = await accepted.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(3, detail.GetProperty("version").GetInt64());
        Assert.Equal("Running", detail.GetProperty("deletion").GetProperty("state").GetString());
        var read = await client.GetFromJsonAsync<JsonElement>(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken);
        Assert.Equal("Running", read.GetProperty("deletion").GetProperty("state").GetString());
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deletion_requested"));
        await AssertProblemAsync(await DeleteAsync(client, tenantId, "\"3\"", slug),
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.deletion_in_progress");
    }

    [Fact]
    public async Task WhileDeletingTheTenantIsLockedAndAFailedDeletionCanBeRetried()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        Assert.Equal(HttpStatusCode.Accepted, (await DeleteAsync(client, tenantId, "\"2\"", slug)).StatusCode);

        await AssertProblemAsync(await StatusAsync(client, tenantId, "\"3\"", "active", "correction"),
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.deletion_in_progress");
        await FailAsync(factory, tenantId);
        var list = await client.GetFromJsonAsync<JsonElement>(Url($"tenants?search={slug}"), TestContext.Current.CancellationToken);
        Assert.Equal("Failed", list.GetProperty("items")[0].GetProperty("deletion").GetProperty("state").GetString());

        var retried = await client.PostAsync(Url($"tenants/{tenantId}/deletion/retry"), null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        var detail = await retried.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Running", detail.GetProperty("deletion").GetProperty("state").GetString());
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deletion_retried"));
    }

    [Fact]
    public async Task ManagingTenantsIsNotEnoughToDeleteOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read", "operator.tenants.manage");
        var slug = await SuspendAsync(client, tenantId);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync(Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(client, tenantId, "\"2\"", slug)).StatusCode);
    }

    // El worker de eliminación no corre solo: cada prueba decide si pasa (DrainAsync), o la que mira «Running» lo perdería a mitad.
    private static QepApiFactory Host(string connectionString) =>
        new(connectionString, operatorTenantId: OperatorTenantId, testServices: services => services.Remove(
            services.Single(descriptor => descriptor.ImplementationType == typeof(TenantDeletionWorker))));

    private static HttpClient Client(QepApiFactory factory) =>
        StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, DeletePermissions);

    private static string Url(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    /// <summary>Inactiva la empresa recién registrada (versión 1 → 2) y devuelve su slug.</summary>
    private static async Task<string> SuspendAsync(HttpClient client, Guid tenantId)
    {
        var response = await StatusAsync(client, tenantId, "\"1\"", "inactive", "cancellation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return detail.GetProperty("slug").GetString()!;
    }

    private static async Task<HttpResponseMessage> StatusAsync(
        HttpClient client, Guid tenantId, string ifMatch, string status, string reason)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url($"tenants/{tenantId}/status"))
        {
            Content = JsonContent.Create(new { status, reason, note = (string?)null }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>El <c>Failed</c> lo pone el proceso en segundo plano al agotar los intentos; aquí se deja a mano.</summary>
    private static async Task FailAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE tenancy.tenant_deletions SET status = 'Failed', attempts = 3 WHERE tenant_id = {tenantId}",
            TestContext.Current.CancellationToken);
    }

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid tenantId, string? ifMatch, string slug)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url($"tenants/{tenantId}/deletion"))
        {
            Content = JsonContent.Create(new { confirmationSlug = slug, note = "Empresa de pruebas" }),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task AddMembershipsAsync(
        QepApiFactory factory, params (Guid UserId, Guid TenantId, bool Removed)[] memberships)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var now = DateTimeOffset.UtcNow;
        foreach (var (userId, tenantId, removed) in memberships)
        {
            var id = new TenantId(tenantId);
            var membership = Membership.CreateActive(MembershipId.New(), userId, id, ["advisor"], "test", now);
            if (removed)
            {
                membership.Remove(await dbContext.Tenants.SingleAsync(tenant => tenant.Id == id, TestContext.Current.CancellationToken), now);
            }

            dbContext.Memberships.Add(membership);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> AuditCountAsync(QepApiFactory factory, Guid tenantId, string action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.SqlQuery<long>(
                $"SELECT count(*) AS \"Value\" FROM audit.entries WHERE action = {action} AND tenant_id = {tenantId}")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}
