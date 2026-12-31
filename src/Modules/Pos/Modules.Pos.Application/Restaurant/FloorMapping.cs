using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

internal static class FloorMapping
{
    private const string Free = "Free";
    private const string Occupied = "Occupied";

    public static FloorDto ToDto(Floor floor, IReadOnlyList<TableCheck> openChecks, TenantCalendar calendar)
    {
        var checkByTable = openChecks.ToDictionary(check => check.TableId);
        var zones = floor.Zones;
        var tables = floor.Tables
            .Select(table =>
            {
                var check = checkByTable.GetValueOrDefault(table.Id);
                return new DiningTableDto(
                    table.Id,
                    table.Name,
                    table.Seats,
                    table.Shape.ToString(),
                    table.X,
                    table.Z,
                    table.WidthM,
                    table.DepthM,
                    table.RotationDeg,
                    FloorGeometry.ZoneOf(table.X, table.Z, zones),
                    check is null ? Free : Occupied,
                    check is null ? null : ToSummary(check, calendar));
            })
            .ToList();
        var occupied = tables.Where(table => table.Check is not null).ToList();

        return new FloorDto(
            floor.Version,
            floor.WidthM,
            floor.LengthM,
            [.. zones.Select(zone => new DiningZoneDto(
                zone.Id, zone.Name, zone.X, zone.Z, zone.WidthM, zone.DepthM, zone.FloorStyle.ToString()))],
            tables,
            [.. floor.Elements.Select(element => new FloorElementDto(
                element.Id, element.Kind.ToString(), element.Name, element.X, element.Z, element.WidthM, element.DepthM,
                element.RotationDeg))],
            new FloorSummaryDto(tables.Count, occupied.Count, occupied.Sum(table => table.Check!.GuestCount)));
    }

    public static TableCheckDto ToDto(TableCheck check, TenantCalendar calendar) =>
        new(
            check.Id.Value,
            check.TableId,
            check.TableName,
            check.GuestCount,
            check.Status.ToString(),
            check.OpenedAt,
            calendar.ToLocal(check.OpenedAt),
            check.WaiterName,
            check.ItemsCount > 0,
            check.BillRequestedAt is not null);

    private static TableCheckSummaryDto ToSummary(TableCheck check, TenantCalendar calendar) =>
        new(
            check.Id.Value,
            check.GuestCount,
            check.OpenedAt,
            calendar.ToLocal(check.OpenedAt),
            check.WaiterName,
            check.ItemsCount > 0,
            check.Currency,
            check.Total,
            check.ReadyItemsCount > 0,
            check.BillRequestedAt is not null,
            check.Total - check.RemainingTotal,
            check.RemainingTotal);
}
