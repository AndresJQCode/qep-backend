using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-07 (copiar módulos entre tenants), semántica 1 y 2.</summary>
public sealed class TenantModuleCopyTests
{
    [Fact]
    public void CopiesTheEffectiveModulesOfTheSourceAndNotTheContractedOnes()
    {
        // quotations contratado sin companies: par roto heredado (D9), no es efectivo y no viaja.
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Catalog, TenantModuleKeys.Customers, TenantModuleKeys.Quotations], []);

        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Customers], plan.ToActivate);
        Assert.Empty(plan.AlreadyActive);
    }

    [Fact]
    public void LeavesOutWhatTheTargetAlreadyHasActive()
    {
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Catalog, TenantModuleKeys.Customers, TenantModuleKeys.Pipeline],
            [TenantModuleKeys.Customers]);

        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Pipeline], plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Customers], plan.AlreadyActive);
    }

    [Fact]
    public void ReturnsTheKeysInTheOrderOfTheCatalog()
    {
        var plan = TenantModuleCopy.Plan(TenantModuleKeys.All.Reverse(), [TenantModuleKeys.Wms, TenantModuleKeys.Catalog]);

        Assert.Equal(
            TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Catalog && key != TenantModuleKeys.Wms),
            plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Wms], plan.AlreadyActive);
    }

    // P1: sólo agrega. Lo que el destino tiene y el origen no, no aparece en ninguna lista.
    [Fact]
    public void ASourceThatIsASubsetActivatesNothingAndNeverTurnsAnythingOff()
    {
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Catalog], [TenantModuleKeys.Catalog, TenantModuleKeys.Messaging]);

        Assert.Empty(plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Catalog], plan.AlreadyActive);
    }

    // Con la semántica del efectivo el lote nunca falla por dependencias, aunque el destino traiga un par roto.
    [Fact]
    public void ThePlanIsAlwaysAConsistentActivationBatch()
    {
        TenantModuleKey[] source = [.. TenantModuleKeys.All];
        TenantModuleKey[] target = [TenantModuleKeys.Quotations, TenantModuleKeys.Payroll];

        var plan = TenantModuleCopy.Plan(source, target);

        var changes = TenantModuleChangeBatch.Plan(
            target.ToDictionary(key => key, _ => TenantModuleStatus.Active),
            plan.ToActivate.Select(key => new RequestedModuleChange(key, TenantModuleStatus.Active)).ToArray(),
            ChangeReason.Contract);
        Assert.Equal(plan.ToActivate, changes.Select(change => change.Key));
    }
}
