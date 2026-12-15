using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ServiceTypeTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static ServiceVariantSnapshot Snapshot(string name = "Desarrollo a la medida", string code = "SRV-001") =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), name, code);

    private static ServiceType NewType() => ServiceType.Create(Tenant, "Desarrollo", Snapshot(), Now);

    [Fact]
    public void MarkingAndUnmarkingDefaultBumpsTheVersion()
    {
        var type = NewType();
        var initial = type.Version;

        type.MarkDefault(Now);
        Assert.True(type.IsDefault);
        Assert.Equal(initial + 1, type.Version);

        type.UnmarkDefault(Now);
        Assert.False(type.IsDefault);
        Assert.Equal(initial + 2, type.Version);
    }

    [Fact]
    public void ArchivingADefaultUnmarksIt()
    {
        var type = NewType();
        type.MarkDefault(Now);

        type.Archive(Now);

        Assert.True(type.IsArchived);
        Assert.False(type.IsDefault);
    }

    [Fact]
    public void AnArchivedTypeCannotBeMarkedDefault()
    {
        var type = NewType();
        type.Archive(Now);

        var exception = Assert.Throws<ProjectsDomainException>(() => type.MarkDefault(Now));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["IsDefault"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void RestoreBringsItBackWithoutDefault()
    {
        var type = NewType();
        type.MarkDefault(Now);
        type.Archive(Now);

        type.Restore(Now);

        Assert.False(type.IsArchived);
        Assert.False(type.IsDefault);
    }

    [Fact]
    public void ArchivingTwiceChangesNothingTheSecondTime()
    {
        var type = NewType();
        Assert.True(type.Archive(Now));
        var version = type.Version;

        Assert.False(type.Archive(Now));
        Assert.Equal(version, type.Version);
    }

    [Fact]
    public void TheSnapshotFitsTheVariantNameTo200()
    {
        var snapshot = Snapshot(name: new string('a', 250));

        Assert.Equal(200, snapshot.Name.Length);
        Assert.EndsWith("…", snapshot.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateRenamesPointsToAnotherVariantAndBumpsTheVersion()
    {
        var type = NewType();
        var version = type.Version;
        var other = Snapshot("Soporte", "SRV-002");

        type.Update(" Soporte mensual ", other, Now);

        Assert.Equal("Soporte mensual", type.Name);
        Assert.Equal(other, type.Variant);
        Assert.Equal(version + 1, type.Version);
    }
}
