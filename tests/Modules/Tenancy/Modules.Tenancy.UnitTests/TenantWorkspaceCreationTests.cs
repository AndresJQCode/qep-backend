using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Modules.Tenancy.UnitTests;

/// <summary>El interruptor de creación de workspaces (spec 2026-12-02): nace apagado, en el agregado y en la columna.</summary>
public sealed class TenantWorkspaceCreationTests
{
    [Fact]
    public void ATenantIsBornWithTheSwitchOff()
    {
        var tenant = Tenant.Create(TenantId.New(), "org-test", "Org", "es-CO", "America/Bogota", "yyyy-MM-dd",
            MembershipId.New(), DateTimeOffset.UnixEpoch);

        Assert.False(tenant.AllowMemberWorkspaceCreation);
    }

    // D-3: un pod viejo inserta tenants sin nombrar la columna, y quedan apagados.
    [Fact]
    public void TheColumnIsRequiredAndDefaultsToFalse()
    {
        using var context = new TenancyDbContextFactory().CreateDbContext([]);

        var property = context.Model.FindEntityType(typeof(Tenant))!.FindProperty(nameof(Tenant.AllowMemberWorkspaceCreation));

        Assert.NotNull(property);
        Assert.Equal("allow_member_workspace_creation", property.GetColumnName());
        Assert.False(property.IsNullable);
        Assert.Equal(false, property.GetDefaultValue());
    }
}
