using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>El adaptador Tenancy → Wms (<c>src/Bootstrapper/WmsMemberDirectory.cs</c>) resuelto del contenedor real, contra Postgres.</summary>
public sealed class WmsMemberDirectoryAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Spec 2026-12-13, regla interna: sin nombre se llama por su correo; en otro tenant el id no viene.
    [Fact]
    public async Task FindNamesOfAMemberWithoutNameReturnsItsEmail()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        await ExecuteAsync(database, "UPDATE tenancy.memberships SET display_name = NULL WHERE id = @id", ("id", member));

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IWmsMemberDirectory>();
        var names = await directory.FindNamesAsync(Guid.Parse(TenantId), [member], Ct);
        var ofAnotherTenant = await directory.FindNamesAsync(Guid.Parse(OtherTenantId), [member], Ct);

        Assert.Equal("caller-0002-01@example.com", names[member]);
        Assert.Empty(ofAnotherTenant);
    }

    // Spec 2026-12-07 (perfil operativo) §3.4 y M-16: sólo cuentan las membresías activas del tenant; una suspendida, una retirada y
    // un id inventado no vienen, y las de otro tenant tampoco.
    [Fact]
    public async Task FindActiveReturnsOnlyActiveMembershipsOfTheTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var active = await SeedCallerMembershipAsync(factory);
        var alsoActive = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a1");
        var suspended = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a2");
        var removed = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a3");
        await ExecuteAsync(database, "UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = @id", ("id", suspended));
        await ExecuteAsync(database, "UPDATE tenancy.memberships SET state = 'Removed' WHERE id = @id", ("id", removed));

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IWmsMemberDirectory>();
        var tenant = Guid.Parse(TenantId);
        Guid[] asked = [active, alsoActive, suspended, removed, Guid.CreateVersion7(), active];

        Assert.Equal(
            new HashSet<Guid> { active, alsoActive },
            await directory.FindActiveAsync(tenant, asked, Ct));

        // Otro tenant no ve las membresías de éste, y sin ids no consulta nada.
        Assert.Empty(await directory.FindActiveAsync(Guid.Parse(OtherTenantId), asked, Ct));
        Assert.Empty(await directory.FindActiveAsync(tenant, [], Ct));
    }
}
