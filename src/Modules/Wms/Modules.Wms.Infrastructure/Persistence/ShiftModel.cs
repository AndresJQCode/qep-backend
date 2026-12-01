using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-01 §4.8 (migración <c>AddWarehouseShiftSchedules</c>): el horario de turnos de cada bodega y sus turnos. Dos cosas los
/// escribe la migración a mano, y el snapshot no las conoce: la FK <see cref="WarehouseForeignKey"/> hacia <c>wms.warehouses</c>
/// (<c>RESTRICT</c>; el dominio guarda la bodega como <see cref="Guid"/>, mismo criterio que <c>FK_operator_availability_warehouse</c>) y el
/// índice único <see cref="NameIndex"/> por <c>lower(name)</c>, que es de una expresión. Como EF no conoce ese índice, no sabe ordenar un
/// intercambio de nombres: el reemplazo suelta antes los nombres (<see cref="WarehouseShiftSchedule.ReleaseNames"/>).
/// </summary>
internal static class ShiftModel
{
    public const string SchedulesTable = "warehouse_shift_schedules";
    public const string ShiftsTable = "warehouse_shifts";
    public const string SchedulePrimaryKey = "PK_warehouse_shift_schedules";
    public const string WarehouseForeignKey = "FK_warehouse_shift_schedules_warehouse";
    public const string NameIndex = "IX_warehouse_shifts_name";

    private const string Schema = WmsDbContext.Schema;

    public static void Configure(ModelBuilder modelBuilder)
    {
        var schedule = modelBuilder.Entity<WarehouseShiftSchedule>();
        schedule.ToTable(SchedulesTable, Schema);
        schedule.HasKey(value => new { value.TenantId, value.WarehouseId }).HasName(SchedulePrimaryKey);
        schedule.Property(value => value.TenantId).HasColumnName("tenant_id");
        schedule.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        // Nula = la zona del tenant (spec §4.2).
        schedule.Property(value => value.TimeZone).HasColumnName("time_zone").HasMaxLength(ShiftTimeZones.MaxLength);
        schedule.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        schedule.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        schedule.HasMany(value => value.Shifts)
            .WithOne()
            .HasForeignKey(value => new { value.TenantId, value.WarehouseId })
            .HasConstraintName("FK_warehouse_shifts_schedule")
            .OnDelete(DeleteBehavior.Cascade);
        schedule.Navigation(value => value.Shifts).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_shifts");

        var shift = modelBuilder.Entity<WarehouseShift>();
        shift.ToTable(ShiftsTable, Schema, table =>
        {
            // Horas distintas y en minutos enteros (WarehouseShift.Set).
            table.HasCheckConstraint(
                "CK_warehouse_shifts_hours",
                "starts_at <> ends_at AND extract(second FROM starts_at) = 0 AND extract(second FROM ends_at) = 0");
            // Máscara de ShiftDays: bit 1 << DayOfWeek, al menos un día.
            table.HasCheckConstraint("CK_warehouse_shifts_days", $"days BETWEEN 1 AND {ShiftDays.AllDays}");
        });
        shift.HasKey(value => value.Id);
        shift.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        shift.Property(value => value.TenantId).HasColumnName("tenant_id");
        shift.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        shift.Property(value => value.Name).HasColumnName("name").HasMaxLength(WarehouseShift.NameMaxLength);
        shift.Property(value => value.StartsAt).HasColumnName("starts_at").HasColumnType("time");
        shift.Property(value => value.EndsAt).HasColumnName("ends_at").HasColumnType("time");
        shift.Property(value => value.Days).HasColumnName("days").HasColumnType("smallint");
        shift.Property(value => value.Position).HasColumnName("position").HasColumnType("smallint");
        shift.Ignore(value => value.CrossesMidnight);
        shift.Ignore(value => value.DaysOfWeek);
    }
}
