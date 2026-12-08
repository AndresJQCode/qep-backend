using Modules.Wholesale.Application;

namespace Modules.Wholesale.UnitTests;

/// <summary>
/// Spec 2026-12-08: la empresa facturadora de un distribuidor tiene que tener correo; se copia al proveedor vinculado al
/// aceptar, y sin él el distribuidor no puede mandar órdenes por correo.
/// </summary>
public sealed class DistributorBillingCompanyEmailTests
{
    private readonly DistributorWorld _world = new();

    private static CancellationToken Ct => DistributorWorld.Ct;

    [Fact]
    public async Task OptionsCarryHasEmailPerCompany()
    {
        var without = _world.Companies.Add("Sin correo SAS", email: null);

        var options = await _world.OptionsHandler().HandleAsync(new GetDistributorOptionsQuery(_world.Tenant), Ct);

        Assert.True(options.Companies.Single(company => company.Id == _world.Company.Id).HasEmail);
        Assert.False(options.Companies.Single(company => company.Id == without.Id).HasEmail);
    }
}
