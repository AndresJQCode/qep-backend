using Modules.Tenancy.Domain;
using Modules.Wholesale.Application;

namespace Modules.Wholesale.UnitTests;

/// <summary>D-5 y D-21: los módulos con que nace o se vincula un distribuidor.</summary>
public sealed class WholesaleModuleSetsTests
{
    [Fact]
    public void InvitedDistributorModulesAreCatalogSuppliersAndPurchasesOnly()
    {
        Assert.Equal(
            ["catalog", "suppliers", "purchases"],
            WholesaleModuleSets.InvitedDistributor.Select(key => key.Value));
        Assert.DoesNotContain(TenantModuleKeys.Shopify, WholesaleModuleSets.InvitedDistributor);
        Assert.Equal(["catalog", "suppliers", "purchases"], WholesaleModuleSets.LinkedDistributorRequired.Select(key => key.Value));
    }

    // Spec 2026-12-06: el distribuidor invitado nace sin «Productos» en el menú. Tenancy rechaza un conjunto que no se concede o
    // que no admite esconderse, así que la prueba lo garantiza antes de que llegue al alta.
    [Fact]
    public void InvitedDistributorHidesOnlyCatalogFromTheMenu()
    {
        Assert.Equal(["catalog"], WholesaleModuleSets.InvitedDistributorHiddenInMenu.Select(key => key.Value));
        Assert.All(WholesaleModuleSets.InvitedDistributorHiddenInMenu, key =>
        {
            Assert.Contains(key, WholesaleModuleSets.InvitedDistributor);
            Assert.True(TenantModule.SupportsMenuHiding(key));
        });
        Assert.DoesNotContain(TenantModuleKeys.Suppliers, WholesaleModuleSets.InvitedDistributorHiddenInMenu);
        Assert.DoesNotContain(TenantModuleKeys.Purchases, WholesaleModuleSets.InvitedDistributorHiddenInMenu);
    }

    // Tenancy rechaza un lote que deja un módulo sin sus dependencias: cada conjunto tiene que venir cerrado.
    [Fact]
    public void EveryModuleSetIsClosedUnderItsDependencies()
    {
        foreach (var set in new[] { WholesaleModuleSets.InvitedDistributor, WholesaleModuleSets.LinkedDistributorRequired })
        {
            Assert.All(set, key => Assert.All(TenantModuleKeys.DependenciesOf(key), dependency => Assert.Contains(dependency, set)));
            Assert.Equal(set.Count, set.Distinct().Count());
        }
    }
}
