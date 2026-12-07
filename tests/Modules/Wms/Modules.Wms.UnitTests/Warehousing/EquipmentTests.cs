using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class EquipmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Warehouse = Guid.CreateVersion7();
    private static readonly Guid TypeId = Guid.CreateVersion7();

    private static Equipment Build(
        string code = "CP-01",
        int quantity = 1,
        decimal? maxWeightKg = null,
        decimal? widthCm = null,
        int? compartments = null,
        IEnumerable<EquipmentRestriction>? restrictions = null,
        IEnumerable<PickingMode>? modes = null,
        EquipmentBasePosition? basePosition = null) =>
        Equipment.Create(
            Guid.CreateVersion7(), Tenant, Warehouse, TypeId, code, "Carro 1", quantity, maxWeightKg, null, null, widthCm, null,
            compartments, restrictions ?? [], modes ?? [], EquipmentStatus.Active, basePosition, Now);

    [Fact]
    public void CreateStoresTheCodeTrimmedAndUppercase()
    {
        var equipment = Build(code: "  cp-01.a_2 ");

        Assert.Equal("CP-01.A_2", equipment.Code);
        Assert.Equal("Carro 1", equipment.Name);
        Assert.Equal((Warehouse, TypeId, 1L), (equipment.WarehouseId, equipment.TypeId, equipment.Version));
        Assert.Equal(EquipmentStatus.Active, equipment.Status);
        Assert.Null(equipment.BasePosition);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A B")]
    [InlineData("ÁB")]
    public void ACodeOutsideTheFormatThrows(string code) =>
        Assert.ThrowsAny<ArgumentException>(() => Build(code: code));

    [Fact]
    public void ACodeLongerThan32Throws() =>
        Assert.ThrowsAny<ArgumentException>(() => Build(code: new string('A', Equipment.CodeMaxLength + 1)));

    [Fact]
    public void RestrictionsAndModesAreStoredOnceAndInEnumOrder()
    {
        var equipment = Build(
            restrictions: [EquipmentRestriction.NoFragile, EquipmentRestriction.NoRackAisles, EquipmentRestriction.NoFragile],
            modes: [PickingMode.BatchSortOnCart, PickingMode.SingleOrder, PickingMode.BatchSortOnCart]);

        Assert.Equal([EquipmentRestriction.NoRackAisles, EquipmentRestriction.NoFragile], equipment.Restrictions);
        Assert.Equal([PickingMode.SingleOrder, PickingMode.BatchSortOnCart], equipment.PickingModes);
    }

    [Fact]
    public void UpdateReplacesEveryFieldAndBumpsTheVersion()
    {
        var equipment = Build(
            maxWeightKg: 50, compartments: 4, restrictions: [EquipmentRestriction.FloorLevelOnly], modes: [PickingMode.SingleOrder],
            basePosition: new EquipmentBasePosition(1, 2, 90));
        var otherType = Guid.CreateVersion7();
        var later = Now.AddDays(1);

        equipment.Update(
            otherType, "cp-02", "Carro 2", 3, null, 20.5m, 100, 60, 120, null, [], [PickingMode.BatchSortAfter],
            EquipmentStatus.Maintenance, null, later);

        Assert.Equal(otherType, equipment.TypeId);
        Assert.Equal(("CP-02", "Carro 2", 3), (equipment.Code, equipment.Name, equipment.Quantity));
        Assert.Equal((null, 20.5m, 100m, 60m, 120m, null), (equipment.MaxWeightKg, equipment.MaxVolumeL, equipment.LengthCm, equipment.WidthCm, equipment.HeightCm, equipment.Compartments));
        Assert.Empty(equipment.Restrictions);
        Assert.Equal([PickingMode.BatchSortAfter], equipment.PickingModes);
        Assert.Equal(EquipmentStatus.Maintenance, equipment.Status);
        Assert.Null(equipment.BasePosition);
        Assert.Equal((2L, later, Now), (equipment.Version, equipment.UpdatedAt, equipment.CreatedAt));
        Assert.Equal((Tenant, Warehouse), (equipment.TenantId, equipment.WarehouseId));
    }

    [Fact]
    public void TheBasePositionRoundTrips()
    {
        var equipment = Build(basePosition: new EquipmentBasePosition(12.5m, 3m, 270m));

        Assert.Equal(new EquipmentBasePosition(12.5m, 3m, 270m), equipment.BasePosition);
    }

    [Theory]
    [InlineData(-0.001, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 360)]
    public void ABasePositionOutsideItsRangesThrows(double x, double z, double rotation) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new EquipmentBasePosition((decimal)x, (decimal)z, (decimal)rotation));

    [Fact]
    public void ABasePositionAtTheEdgesIsValid()
    {
        _ = new EquipmentBasePosition(0, 0, 0);
        _ = new EquipmentBasePosition(0, 0, 359.99m);
    }

    [Fact]
    public void AQuantityBelowOneOrANonPositiveMeasureThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(quantity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(maxWeightKg: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(widthCm: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Build(compartments: 0));
    }
}
