using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using QepApiFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-11-30: cada card de /settings guarda sola, con su ruta y el etag de su sección
/// (`sectionETags`). Las rutas de hoy (`PUT /settings`, `/settings/logo`) no cambian.
/// </summary>
public sealed class TenantSettingsSectionsApiTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    // Uno por prueba (xUnit crea una instancia por prueba): las pruebas de la clase comparten el host.
    private readonly string TenantId = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-000000000002";
    private static readonly string[] Sections = ["identity", "regional", "customers"];

    [Fact]
    public async Task GetReturnsTheThreeSectionETags()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var settings = await GetSettingsAsync(client);

        var etags = settings.GetProperty("sectionETags");
        var values = Sections
            .Select(section => etags.GetProperty(section).GetString()!)
            .ToArray();
        Assert.All(values, value => Assert.Matches("^[A-Za-z0-9_-]+$", value));
        Assert.Equal(3, values.Distinct().Count());
        Assert.True(settings.GetProperty("version").GetInt64() > 0);
    }

    private async Task SeedTenantAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        dbContext.Tenants.Add(Tenant.Create(
            new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)),
            $"t-{Guid.NewGuid():N}",
            "QCode Demo",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            MembershipId.New(),
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private HttpClient CreateClient(QepApiFactory factory, string? tenantId = null)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId ?? TenantId);
        return client;
    }

    private async Task<JsonElement> GetSettingsAsync(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{TenantId}/settings", TestContext.Current.CancellationToken);
}
