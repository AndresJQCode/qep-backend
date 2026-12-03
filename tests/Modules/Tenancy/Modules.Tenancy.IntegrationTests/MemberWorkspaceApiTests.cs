using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.MemberWorkspaceApiHarness;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Crear un workspace desde una sesión activa (spec 2026-12-02), con autenticación real.</summary>
// OwnTenancyHost y no el pool: la auth real y el operador son otra fábrica, y un par del pool tiene un solo host.
public sealed class MemberWorkspaceApiTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private RealAuthFactory Factory() => host.Factory(connectionString => new RealAuthFactory(connectionString));

    // § 4.2: la pista del menú llega a todo miembro, también a quien no puede leer /settings, y es de cada tenant.
    [Fact]
    public async Task TheSessionSaysPerTenantWhetherTheMemberCanCreateWorkspaces()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var member = await JoinAsync(factory, owner);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE tenancy.memberships SET roles = '{{cashier}}' WHERE tenant_id = {owner.TenantId} AND user_id = {member.UserId}",
                Ct);
        }

        Assert.False((await SessionTenantAsync(member.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());

        await SetSwitchAsync(factory, owner.TenantId, allowed: true);

        Assert.True((await SessionTenantAsync(member.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
        Assert.True((await SessionTenantAsync(owner.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
    }

    // § 5: un pod viejo inserta tenants sin nombrar la columna.
    [Fact]
    public async Task ATenantInsertedWithoutTheColumnIsOff()
    {
        var factory = Factory();
        var tenantId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO tenancy.tenants (
                id, slug, status, display_name, default_culture, time_zone, date_format,
                owner_membership_id, version, created_at, updated_at)
            VALUES (
                {tenantId}, {NewSlug("viejo")}, 'Active', 'Pod viejo', 'es-CO', 'America/Bogota', 'yyyy-MM-dd',
                {Guid.CreateVersion7()}, 1, now(), now())
            """,
            Ct);

        Assert.False(await dbContext.Database
            .SqlQuery<bool>($"SELECT allow_member_workspace_creation AS \"Value\" FROM tenancy.tenants WHERE id = {tenantId}")
            .SingleAsync(Ct));
    }
}
