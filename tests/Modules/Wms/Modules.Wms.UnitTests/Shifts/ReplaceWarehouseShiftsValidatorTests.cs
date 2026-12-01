using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §7.1: las claves de <c>errors</c> del <c>PUT /warehouses/{id}/shifts</c>, incluido el solape (D-2).</summary>
public sealed class ReplaceWarehouseShiftsValidatorTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("01900000-0000-7000-8000-0000000000aa");

    private static WarehouseShiftRequest Shift(string? name, string? startsAt, string? endsAt, params string[] days) =>
        new(null, name, startsAt, endsAt, days);

    private static List<string> Errors(string? timeZone, params WarehouseShiftRequest?[] shifts) =>
        [.. new ReplaceWarehouseShiftsValidator()
            .Validate(new ReplaceWarehouseShiftsCommand(Tenant, Warehouse, timeZone, shifts, 0))
            .Errors.Select(error => error.PropertyName)
            .Distinct()
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void AValidScheduleHasNoErrors()
    {
        Assert.Empty(Errors(
            "America/Bogota",
            Shift("Mañana", "06:00", "14:00", "Monday", "Tuesday"),
            Shift("Noche", "22:00", "06:00", "Monday", "Tuesday")));
        Assert.Empty(Errors(null));
    }

    [Fact]
    public void AnUnknownTimeZoneNamesItsField() =>
        Assert.Equal(["timeZone"], Errors("Mars/Olympus"));

    [Fact]
    public void MoreThanTenShiftsIsTheListField()
    {
        var shifts = Enumerable.Range(0, 11).Select(index => Shift($"T{index}", $"{index:00}:00", $"{index:00}:30", "Monday")).ToArray();

        Assert.Equal(["shifts"], Errors(null, shifts));
    }

    [Fact]
    public void EachItemNamesItsOwnFields()
    {
        var errors = Errors(
            null,
            Shift("", "6:00", "14:00", "Monday"),
            Shift(new string('x', 61), "06:00", "06:00", "Funday"),
            Shift("Tarde", "14:00", "22:00"),
            Shift("tarde", "23:00", "23:30", "Tuesday", "Tuesday"),
            null);

        Assert.Equal(
            [
                "shifts[0].name", "shifts[0].startsAt",
                "shifts[1].days", "shifts[1].endsAt", "shifts[1].name",
                "shifts[2].days",
                "shifts[3].days", "shifts[3].name",
                "shifts[4].name",
            ],
            errors);
    }

    [Fact]
    public void ARepeatedIdIsItsField()
    {
        var id = Guid.CreateVersion7();

        var errors = Errors(
            null,
            new WarehouseShiftRequest(id, "Mañana", "06:00", "14:00", ["Monday"]),
            new WarehouseShiftRequest(id, "Tarde", "14:00", "22:00", ["Monday"]));

        Assert.Equal(["shifts[1].id"], errors);
    }

    [Fact]
    public void OverlapIsTheStartOfTheLaterShiftAndNamesTheOtherAndTheDay()
    {
        var result = new ReplaceWarehouseShiftsValidator().Validate(new ReplaceWarehouseShiftsCommand(
            Tenant,
            Warehouse,
            null,
            [Shift("Mañana", "06:00", "14:00", "Monday", "Wednesday"), Shift("Intermedio", "10:00", "18:00", "Wednesday")],
            0));

        var error = Assert.Single(result.Errors);
        Assert.Equal("shifts[1].startsAt", error.PropertyName);
        Assert.Contains("Mañana", error.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("miércoles", error.ErrorMessage, StringComparison.Ordinal);
    }
}
