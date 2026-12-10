using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class EquipmentTypeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Fact]
    public void CreateTrimsTheNameStartsAtVersionOneAndIsNotASeed()
    {
        var id = Guid.CreateVersion7();

        var type = EquipmentType.Create(id, Tenant, "  Carro de picking  ", Now);

        Assert.Equal((id, Tenant, "Carro de picking", false, 1L), (type.Id, type.TenantId, type.Name, type.IsSeed, type.Version));
        Assert.Equal((Now, Now), (type.CreatedAt, type.UpdatedAt));
    }

    [Fact]
    public void ASeedKeepsItsMarkWhenRenamed()
    {
        var seed = EquipmentType.CreateSeed(Guid.CreateVersion7(), Tenant, "Canastilla", Now);
        Assert.True(seed.IsSeed);

        seed.Rename("Canasta", Now.AddHours(1));

        Assert.True(seed.IsSeed);
        Assert.Equal("Canasta", seed.Name);
    }

    [Fact]
    public void RenamingTrimsAndBumpsTheVersion()
    {
        var type = EquipmentType.Create(Guid.CreateVersion7(), Tenant, "Contenedor", Now);
        var later = Now.AddHours(2);

        type.Rename("  Contenedor grande ", later);

        Assert.Equal("Contenedor grande", type.Name);
        Assert.Equal(2L, type.Version);
        Assert.Equal(later, type.UpdatedAt);
        Assert.Equal(Now, type.CreatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyNameThrows(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => EquipmentType.Create(Guid.CreateVersion7(), Tenant, name, Now));
        var type = EquipmentType.Create(Guid.CreateVersion7(), Tenant, "Ok", Now);
        Assert.ThrowsAny<ArgumentException>(() => type.Rename(name, Now));
    }

    [Fact]
    public void AnEmptyOrTooLongNameThrows()
    {
        var tooLong = new string('N', EquipmentType.NameMaxLength + 1);

        Assert.ThrowsAny<ArgumentException>(() => EquipmentType.Create(Guid.CreateVersion7(), Tenant, tooLong, Now));
        Assert.ThrowsAny<ArgumentException>(() => EquipmentType.Create(Guid.CreateVersion7(), Tenant, string.Empty, Now));
        Assert.Equal(80, EquipmentType.NameMaxLength);
        _ = EquipmentType.Create(Guid.CreateVersion7(), Tenant, new string('N', 80), Now);
    }
}
