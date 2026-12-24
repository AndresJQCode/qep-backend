using BuildingBlocks.Infrastructure;

namespace Bootstrapper.UnitTests;

/// <summary>El candado que toman Projects y Facturación electrónica sobre un cobro (tarjeta 677, CA-3): los dos tienen que armar la misma clave.
/// </summary>
public sealed class ProjectChargeInvoiceLockTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Charge = Guid.Parse("01900000-0000-7000-8000-0000000000c1");

    [Fact]
    public void TheKeyNamesTheTenantAndTheCharge()
    {
        Assert.Equal(
            "invoicing.project-charge:01900000000070008000000000000001:019000000000700080000000000000c1",
            ProjectChargeInvoiceLock.KeyFor(Tenant, Charge));
    }

    [Fact]
    public void AnotherTenantOrAnotherChargeIsAnotherKey()
    {
        var key = ProjectChargeInvoiceLock.KeyFor(Tenant, Charge);

        Assert.NotEqual(key, ProjectChargeInvoiceLock.KeyFor(Charge, Charge));
        Assert.NotEqual(key, ProjectChargeInvoiceLock.KeyFor(Tenant, Tenant));
        Assert.Equal(key, ProjectChargeInvoiceLock.Exclusive(Tenant, Charge).GetArgument(0));
    }
}
