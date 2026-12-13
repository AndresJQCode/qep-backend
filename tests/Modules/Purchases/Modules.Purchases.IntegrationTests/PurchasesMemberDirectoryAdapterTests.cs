using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;

namespace Modules.Purchases.IntegrationTests;

/// <summary>El adaptador Tenancy → Purchases (<c>src/Bootstrapper/PurchasesMemberDirectory.cs</c>) resuelto del contenedor real.</summary>
public sealed class PurchasesMemberDirectoryAdapterTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: quien creó la orden y no tiene nombre se llama por su correo.
    [Fact]
    public async Task FindNamesOfAMemberWithoutNameReturnsItsEmail()
    {
        var factory = host.Factory;
        var tenant = await PurchasesApiHarness.NewTenantAsync(factory);
        await PurchasesApiHarness.ExecuteAsync(
            factory, $"UPDATE tenancy.memberships SET display_name = NULL WHERE id = {tenant.MemberId}");

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IPurchasesMemberDirectory>();
        var names = await directory.FindNamesAsync(tenant.TenantId, [tenant.MemberId], Ct);

        Assert.Equal($"compras-{tenant.SubjectId:N}@example.com", names[tenant.MemberId]);
    }
}
