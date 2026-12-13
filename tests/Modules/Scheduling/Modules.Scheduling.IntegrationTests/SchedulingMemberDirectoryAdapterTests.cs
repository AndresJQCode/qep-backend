using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Scheduling.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Scheduling.IntegrationTests.SchedulingApiHarness;

namespace Modules.Scheduling.IntegrationTests;

/// <summary>
/// El adaptador Tenancy → Agenda (<c>src/Bootstrapper/SchedulingMemberDirectory.cs</c>) resuelto del contenedor real. El miembro sin
/// nombre es propio de la prueba, en un tenant propio.
/// </summary>
public sealed class SchedulingMemberDirectoryAdapterTests(SchedulingApiWorld world) : IClassFixture<SchedulingApiWorld>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: un miembro sin nombre se llama por su correo.
    [Fact]
    public async Task AMemberWithoutNameIsNamedByItsEmail()
    {
        using var tenant = await NewTenantAsync(world.Factory);
        var (memberId, userId) = await SeedMemberAsync(world.Factory, tenant.IdText, "sin-nombre@example.com", "Temporal");

        await using var scope = world.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE tenancy.memberships SET display_name = NULL WHERE id = {memberId}", Ct);
        var directory = scope.ServiceProvider.GetRequiredService<ISchedulingMemberDirectory>();

        var found = await directory.FindAsync(tenant.Id, [memberId], Ct);
        var bySubject = await directory.FindBySubjectAsync(tenant.Id, userId, Ct);

        // El harness antepone un sufijo único al correo.
        Assert.EndsWith("-sin-nombre@example.com", Assert.Single(found).DisplayName, StringComparison.Ordinal);
        Assert.EndsWith("-sin-nombre@example.com", bySubject!.DisplayName, StringComparison.Ordinal);
    }
}
