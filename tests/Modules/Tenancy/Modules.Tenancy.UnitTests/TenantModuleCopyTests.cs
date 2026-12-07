using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-07 (copiar módulos entre tenants): el destino queda igual al efectivo del origen.</summary>
public sealed class TenantModuleCopyTests
{
    [Fact]
    public void CopiesTheEffectiveModulesOfTheSourceAndNotTheContractedOnes()
    {
        // quotations contratado sin companies: par roto heredado (D9), no es efectivo y no viaja.
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Catalog, TenantModuleKeys.Customers, TenantModuleKeys.Quotations], []);

        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Customers], plan.ToActivate);
        Assert.Empty(plan.ToDeactivate);
        Assert.Empty(plan.Unchanged);
    }

    [Fact]
    public void ActivatesWhatIsMissingTurnsOffWhatTheSourceDoesNotHaveAndKeepsTheRest()
    {
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Catalog, TenantModuleKeys.Customers, TenantModuleKeys.Pipeline],
            [TenantModuleKeys.Messaging, TenantModuleKeys.Customers, TenantModuleKeys.Wms]);

        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Pipeline], plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Messaging, TenantModuleKeys.Wms], plan.ToDeactivate);
        Assert.Equal([TenantModuleKeys.Customers], plan.Unchanged);
    }

    // Un activo del destino sin sus dependencias (par roto, no efectivo) también se apaga si el origen no lo tiene.
    [Fact]
    public void ABrokenPairOfTheTargetIsTurnedOffToo()
    {
        var plan = TenantModuleCopy.Plan([TenantModuleKeys.Catalog], [TenantModuleKeys.Quotations]);

        Assert.Equal([TenantModuleKeys.Catalog], plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Quotations], plan.ToDeactivate);
        Assert.Empty(plan.Unchanged);
    }

    // El par roto del origen tampoco es efectivo: en el destino se apaga lo que ahí no es efectivo en el origen.
    [Fact]
    public void ABrokenPairOfTheSourceIsNotKeptInTheTarget()
    {
        var plan = TenantModuleCopy.Plan(
            [TenantModuleKeys.Pipeline], [TenantModuleKeys.Customers, TenantModuleKeys.Pipeline]);

        Assert.Empty(plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Customers, TenantModuleKeys.Pipeline], plan.ToDeactivate);
    }

    [Fact]
    public void ReturnsTheKeysInTheOrderOfTheCatalog()
    {
        var plan = TenantModuleCopy.Plan(TenantModuleKeys.All.Reverse(), [TenantModuleKeys.Wms, TenantModuleKeys.Catalog]);

        Assert.Equal(
            TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Catalog && key != TenantModuleKeys.Wms),
            plan.ToActivate);
        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Wms], plan.Unchanged);
        Assert.Equal(
            TenantModuleKeys.All,
            TenantModuleCopy.Plan([], TenantModuleKeys.All.Reverse()).ToDeactivate);
    }

    [Fact]
    public void TwoEqualTenantsHaveNothingToChange()
    {
        var plan = TenantModuleCopy.Plan([TenantModuleKeys.Catalog], [TenantModuleKeys.Catalog]);

        Assert.Empty(plan.ToActivate);
        Assert.Empty(plan.ToDeactivate);
        Assert.Equal([TenantModuleKeys.Catalog], plan.Unchanged);
    }

    // Primero el lote de activación y, sobre ese estado, el de apagado: ninguno puede fallar por dependencias.
    [Fact]
    public void BothBatchesAreAlwaysConsistent()
    {
        TenantModuleKey[] source = [TenantModuleKeys.Catalog, TenantModuleKeys.Companies, TenantModuleKeys.Pos, TenantModuleKeys.Messaging, TenantModuleKeys.Ai];
        TenantModuleKey[] target = [TenantModuleKeys.Quotations, TenantModuleKeys.Payroll, TenantModuleKeys.Customers, TenantModuleKeys.Pipeline];
        var stored = target.ToDictionary(key => key, _ => TenantModuleStatus.Active);

        var plan = TenantModuleCopy.Plan(source, target);

        var activations = TenantModuleChangeBatch.Plan(
            stored,
            plan.ToActivate.Select(key => new RequestedModuleChange(key, TenantModuleStatus.Active)).ToArray(),
            ChangeReason.Contract);
        foreach (var change in activations)
        {
            stored[change.Key] = change.To;
        }

        var deactivations = TenantModuleChangeBatch.Plan(
            stored,
            plan.ToDeactivate.Select(key => new RequestedModuleChange(key, TenantModuleStatus.Inactive)).ToArray(),
            ChangeReason.Cancellation);
        foreach (var change in deactivations)
        {
            stored[change.Key] = change.To;
        }

        Assert.Equal(
            source.ToHashSet(),
            stored.Where(entry => entry.Value == TenantModuleStatus.Active).Select(entry => entry.Key).ToHashSet());
    }
}
