using Microsoft.Extensions.DependencyInjection;
using Modules.Wholesale.Application;

namespace Modules.Wholesale.IntegrationTests;

/// <summary>El adaptador Tenancy → Wholesale (<c>src/Bootstrapper/WholesaleMemberDirectory.cs</c>) resuelto del contenedor real.</summary>
public sealed class WholesaleMemberDirectoryAdapterTests(SharedWholesaleHost host) : IClassFixture<SharedWholesaleHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: un asesor sin nombre se llama por su correo; un id que no existe no viene.
    [Fact]
    public async Task AnAdvisorWithoutNameIsNamedByItsEmail()
    {
        var factory = host.Factory;
        var tenant = await WholesaleApiHarness.NewTenantAsync(factory);
        await WholesaleApiHarness.ExecuteAsync(
            factory, $"UPDATE tenancy.memberships SET display_name = NULL WHERE id = {tenant.MemberId}");
        var email = WholesaleApiHarness.EmailOf(tenant);

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IWholesaleMemberDirectory>();
        var active = await directory.ListActiveAsync(tenant.TenantId, Ct);
        var names = await directory.FindNamesAsync(tenant.TenantId, [tenant.MemberId, Guid.CreateVersion7()], Ct);

        Assert.Equal(new WholesaleMember(tenant.MemberId, email), Assert.Single(active));
        Assert.Equal([tenant.MemberId], names.Keys);
        Assert.Equal(email, names[tenant.MemberId]);
    }
}
