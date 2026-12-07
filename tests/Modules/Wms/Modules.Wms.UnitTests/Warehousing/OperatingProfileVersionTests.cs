using System.Reflection;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileVersionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Warehouse = Guid.CreateVersion7();
    private static readonly Guid Alice = Guid.CreateVersion7();
    private static readonly Guid Bob = Guid.CreateVersion7();

    internal static OperatingProfileSettings Settings(
        IReadOnlyList<string>? goals = null, IReadOnlyList<string>? cutoffs = null) =>
        new(
            new OperatingProfileOverrides(null, null, null, null, null),
            cutoffs ?? ["10:00", "15:00"],
            30,
            20,
            ["Zone", "Bin"],
            "Fefo",
            [],
            null,
            [],
            [],
            "SplitAny",
            goals ?? OperatingProfileCatalog.Goals);

    private static OperatingProfileVersion Build(int number = 1, OperatingProfileSettings? profile = null) =>
        OperatingProfileVersion.Save(Guid.CreateVersion7(), Tenant, Warehouse, number, profile ?? Settings(), Alice, Now);

    [Fact]
    public void SaveStartsSavedAtVersionOneWithoutActivationStamps()
    {
        var version = Build(number: 3);

        Assert.Equal(OperatingProfileStatus.Saved, version.Status);
        Assert.Equal((Tenant, Warehouse, 3, 1L), (version.TenantId, version.WarehouseId, version.Number, version.Version));
        Assert.Equal((Alice, Now), (version.CreatedBy, version.CreatedAt));
        Assert.Null(version.ActivatedBy);
        Assert.Null(version.ActivatedAt);
        Assert.Null(version.SupersededBy);
        Assert.Null(version.SupersededAt);
        Assert.Equal(1, version.SchemaVersion);
    }

    [Fact]
    public void ActivatingASavedVersionStampsWhoAndWhen()
    {
        var version = Build();
        var later = Now.AddMinutes(5);

        version.Activate(Bob, later);

        Assert.Equal(OperatingProfileStatus.Active, version.Status);
        Assert.Equal((Bob, later), (version.ActivatedBy, version.ActivatedAt));
        Assert.Null(version.SupersededBy);
        Assert.Null(version.SupersededAt);
        Assert.Equal(2L, version.Version);
    }

    [Fact]
    public void SupersedingStampsWhoAndWhenAndOnlyAnActiveVersionCanBeSuperseded()
    {
        var saved = Build();
        Assert.Throws<InvalidOperationException>(() => saved.Supersede(Bob, Now));
        Assert.Equal(OperatingProfileStatus.Saved, saved.Status);

        var version = Build();
        version.Activate(Alice, Now);
        var later = Now.AddHours(1);

        version.Supersede(Bob, later);

        Assert.Equal(OperatingProfileStatus.Superseded, version.Status);
        Assert.Equal((Bob, later), (version.SupersededBy, version.SupersededAt));
        Assert.Equal((Alice, Now), (version.ActivatedBy, version.ActivatedAt));
        Assert.Equal(3L, version.Version);
        Assert.Throws<InvalidOperationException>(() => version.Supersede(Bob, later));
    }

    [Fact]
    public void ReactivatingASupersededVersionClearsItsSupersededStamps()
    {
        var version = Build();
        version.Activate(Alice, Now);
        version.Supersede(Bob, Now.AddHours(1));
        var again = Now.AddHours(2);

        version.Activate(Alice, again);

        Assert.Equal(OperatingProfileStatus.Active, version.Status);
        Assert.Equal((Alice, again), (version.ActivatedBy, version.ActivatedAt));
        Assert.Null(version.SupersededBy);
        Assert.Null(version.SupersededAt);
        Assert.Equal(4L, version.Version);
    }

    [Fact]
    public void ActivatingAnActiveVersionThrows()
    {
        var version = Build();
        version.Activate(Alice, Now);

        Assert.Throws<InvalidOperationException>(() => version.Activate(Bob, Now.AddMinutes(1)));

        Assert.Equal((Alice, 2L), (version.ActivatedBy, version.Version));
    }

    [Fact]
    public void SaveRejectsGoalsThatAreNotAPermutationAndRepeatedCutoffs()
    {
        Assert.Throws<ArgumentException>(() => Build(number: 0));
        Assert.Throws<ArgumentException>(() => Build(profile: Settings(goals: [.. OperatingProfileCatalog.Goals.Skip(1)])));
        Assert.Throws<ArgumentException>(() => Build(profile: Settings(goals: [.. OperatingProfileCatalog.Goals, "MeetCutoffs"])));
        Assert.Throws<ArgumentException>(() => Build(profile: Settings(goals: [.. OperatingProfileCatalog.Goals.Skip(1), "Unknown"])));
        Assert.Throws<ArgumentException>(() => Build(profile: Settings(goals: [.. OperatingProfileCatalog.Goals.Skip(1), OperatingProfileCatalog.Goals[1]])));
        Assert.Throws<ArgumentException>(() => Build(profile: Settings(cutoffs: ["10:00", "10:00"])));

        var reversed = Build(profile: Settings(goals: [.. OperatingProfileCatalog.Goals.Reverse()]));
        Assert.Equal(OperatingProfileCatalog.Goals.Reverse(), reversed.Profile.Goals);
    }

    [Fact]
    public void TheProfileHasNoSetter()
    {
        var type = typeof(OperatingProfileVersion);

        Assert.DoesNotContain(
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance),
            property => property.SetMethod is { IsPublic: true });

        var methodsTakingTheProfile = type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.GetParameters().Any(parameter => parameter.ParameterType == typeof(OperatingProfileSettings)))
            .Select(method => method.Name);
        Assert.Equal(["Save"], methodsTakingTheProfile);
    }
}
