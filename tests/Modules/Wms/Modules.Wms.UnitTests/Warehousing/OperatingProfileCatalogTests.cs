using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileCatalogTests
{
    private static void AssertUnique(IReadOnlyCollection<string> keys) =>
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());

    [Fact]
    public void ThereAreExactlySevenGoalsWithUniqueKeys()
    {
        Assert.Equal(7, OperatingProfileCatalog.Goals.Count);
        AssertUnique(OperatingProfileCatalog.Goals);
        Assert.Equal("MeetCutoffs", OperatingProfileCatalog.Goals[0]);
    }

    [Fact]
    public void EveryRuleBelongsToAKnownGroup()
    {
        AssertUnique(OperatingProfileCatalog.RuleGroups);
        AssertUnique([.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)]);
        Assert.Equal(9, OperatingProfileCatalog.Rules.Count);
        Assert.All(OperatingProfileCatalog.Rules, rule => Assert.Contains(rule.Group, OperatingProfileCatalog.RuleGroups));
        Assert.All(OperatingProfileCatalog.RuleGroups, group => Assert.Contains(OperatingProfileCatalog.Rules, rule => rule.Group == group));
    }

    [Fact]
    public void EveryCatalogKeyHasAText()
    {
        var catalogs = new (IReadOnlyCollection<string> Keys, IReadOnlyDictionary<string, string> Texts)[]
        {
            (OperatingProfileCatalog.Goals, OperatingProfileCatalogTexts.Goals),
            ([.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)], OperatingProfileCatalogTexts.Rules),
            (OperatingProfileCatalog.RuleGroups, OperatingProfileCatalogTexts.RuleGroups),
            (OperatingProfileCatalog.PickingModes, OperatingProfileCatalogTexts.PickingModes),
            (OperatingProfileCatalog.IdMethods, OperatingProfileCatalogTexts.IdMethods),
            (OperatingProfileCatalog.Checks, OperatingProfileCatalogTexts.Checks),
            (OperatingProfileCatalog.SplitPolicies, OperatingProfileCatalogTexts.SplitPolicies),
            (OperatingProfileCatalog.Allocations, OperatingProfileCatalogTexts.Allocations),
            (OperatingProfileCatalog.FactSources, OperatingProfileCatalogTexts.FactSources),
        };

        foreach (var (keys, texts) in catalogs)
        {
            AssertUnique(keys);
            Assert.Equal(keys.Order(StringComparer.Ordinal), texts.Keys.Order(StringComparer.Ordinal));
            Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(texts[key])));
        }
    }

    [Fact]
    public void PickLocationKindsAreEveryLocationKindButVirtual()
    {
        Assert.Equal(
            Enum.GetValues<LocationKind>().Where(kind => kind != LocationKind.Virtual).Select(kind => kind.ToString()),
            OperatingProfileCatalog.PickLocationKinds);
        Assert.DoesNotContain("Virtual", OperatingProfileCatalog.PickLocationKinds);
    }

    [Fact]
    public void PickingModesAreTheSamePickingModesOfEquipment() =>
        Assert.Equal(Enum.GetNames<PickingMode>(), OperatingProfileCatalog.PickingModes);
}
