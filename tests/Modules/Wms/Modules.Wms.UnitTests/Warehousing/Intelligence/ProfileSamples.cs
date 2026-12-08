using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Perfiles y equipos para las pruebas puras: cada prueba cambia con <c>with</c> sólo lo que mira.</summary>
internal static class ProfileSamples
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public static OperatingProfileSettings Settings() =>
        new(
            new OperatingProfileOverrides(null, null, null, null, null),
            [],
            0,
            120,
            ["Bin"],
            "Fifo",
            [],
            null,
            [],
            [],
            "SplitAny",
            OperatingProfileCatalog.Goals);

    public static SortingSettings Sorting(Guid? zone, int positions = 20, int maxOrders = 20, int unitsPerHour = 600) =>
        new(zone, positions, 1, maxOrders, "PrintedLabel", [], 1, 1, unitsPerHour);

    public static OperatorQualification Operator(
        Guid member, bool picks = true, IReadOnlyList<Guid>? zones = null, IReadOnlyList<Guid>? equipmentTypes = null) =>
        new(member, picks, null, zones ?? [], equipmentTypes ?? []);

    public static Equipment Equipment(
        string code = "CARRO",
        PickingMode[]? modes = null,
        decimal? maxWeightKg = null,
        decimal? maxVolumeL = null,
        int? compartments = null,
        EquipmentRestriction[]? restrictions = null,
        EquipmentStatus status = EquipmentStatus.Active,
        Guid? typeId = null,
        int quantity = 1) =>
        Domain.Warehousing.Equipment.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            typeId ?? Guid.NewGuid(),
            code,
            code,
            quantity,
            maxWeightKg,
            maxVolumeL,
            null,
            null,
            null,
            compartments,
            restrictions ?? [],
            modes ?? [PickingMode.BatchSortAfter],
            status,
            null,
            Now);
}
