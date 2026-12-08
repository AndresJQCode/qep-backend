using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using SlugFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-11-19 (onboarding por link) §3b: el servidor sugiere un slug libre a partir de la razón social. Si está tomado
/// o reservado, agrega <c>-2</c>, <c>-3</c>… hasta encontrar uno libre. Cableado de DI y lectura real de la base.
/// </summary>
public sealed class TenantSlugSuggestionsTests
{
    [Fact]
    public async Task ATakenSlugGetsTheNextSuffix()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        await using (var seed = factory.Services.CreateAsyncScope())
        {
            var dbContext = seed.ServiceProvider.GetRequiredService<TenancyDbContext>();
            AddTenant(dbContext, "ferreteria-central");
            AddTenant(dbContext, "ferreteria-central-2");
            await dbContext.SaveChangesAsync(ct);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var suggestions = scope.ServiceProvider.GetRequiredService<ITenantSlugSuggestions>();

        Assert.Equal("ferreteria-central-3", await suggestions.SuggestAsync("Ferretería Central", ct));
        Assert.Equal("ferreteria-norte", await suggestions.SuggestAsync("Ferretería Norte", ct));
    }

    [Fact]
    public async Task AReservedSlugGetsASuffix()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;

        await using var scope = factory.Services.CreateAsyncScope();
        var suggestions = scope.ServiceProvider.GetRequiredService<ITenantSlugSuggestions>();

        Assert.True(TenantSlugReservations.IsReserved("soporte"));
        Assert.Equal("soporte-2", await suggestions.SuggestAsync("Soporte", ct));
    }

    // Spec 2026-12-08: el registro público es anónimo, así que la serie consecutiva tiene tope y después va un sufijo al azar.
    [Fact]
    public async Task AfterTwentyTakenCandidatesTheSuffixIsRandom()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var suggestions = scope.ServiceProvider.GetRequiredService<ITenantSlugSuggestions>();
        AddTenant(dbContext, "bodega-llena");
        for (var number = 2; number <= 19; number++)
        {
            AddTenant(dbContext, $"bodega-llena-{number}");
        }

        await dbContext.SaveChangesAsync(ct);
        Assert.Equal("bodega-llena-20", await suggestions.SuggestAsync("Bodega Llena", ct));
        AddTenant(dbContext, "bodega-llena-20");
        await dbContext.SaveChangesAsync(ct);

        Assert.Matches("^bodega-llena-[0-9]{6}$", await suggestions.SuggestAsync("Bodega Llena", ct));
    }

    private static void AddTenant(TenancyDbContext dbContext, string slug) =>
        dbContext.Tenants.Add(Tenant.Create(
            TenantId.New(), slug, slug, "es-CO", "America/Bogota", "dd/MM/yyyy", MembershipId.New(),
            DateTimeOffset.UtcNow));
}
