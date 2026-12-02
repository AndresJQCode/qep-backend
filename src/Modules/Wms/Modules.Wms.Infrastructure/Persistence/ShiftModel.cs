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
    public const string OperatorShiftsTable = "operator_shifts";
    public const string OpenIndex = "IX_operator_shifts_open";
    public const string OperatorShiftExtensionsTable = "operator_shift_extensions";

    private const string Schema = WmsDbContext.Schema;
    private const int EnumMaxLength = 16;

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

        ConfigureOperatorShift(modelBuilder);
    }

    // Spec 2026-12-01 §4.8 (migración AddOperatorShifts): el turno del operario. Sin FK hacia el horario (el turno puede borrarse) ni hacia
    // la bodega (la fila de disponibilidad ya la tiene y esto es historia). Los mismos valores que los enums: un valor nuevo es una migración
    // (el CHECK) y KnownShiftValues lo cubre solo.
    private static void ConfigureOperatorShift(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<OperatorShift>();
        row.ToTable(OperatorShiftsTable, Schema, table =>
        {
            table.HasCheckConstraint("CK_operator_shifts_end_kind", "end_kind IN ('Schedule','MaxDuration')");
            table.HasCheckConstraint(
                "CK_operator_shifts_end",
                "(ended_at IS NULL) = (end_reason IS NULL) AND (end_reason IS NULL OR end_reason IN ('Operator','ShiftEnd','MaxDuration'))");
        });
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(value => value.TenantId).HasColumnName("tenant_id");
        // La membresía (Tenancy): referencia blanda, otro esquema. Está en WmsUserReferenceProbe.
        row.Property(value => value.MemberId).HasColumnName("member_id");
        row.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        row.Property(value => value.ScheduleShiftId).HasColumnName("schedule_shift_id");
        row.Property(value => value.ShiftName).HasColumnName("shift_name").HasMaxLength(WarehouseShift.NameMaxLength);
        row.Property(value => value.BusinessDay).HasColumnName("business_day").HasColumnType("date");
        row.Property(value => value.StartedAt).HasColumnName("started_at");
        row.Property(value => value.ScheduledEndsAt).HasColumnName("scheduled_ends_at");
        row.Property(value => value.EndsAt).HasColumnName("ends_at");
        row.Property(value => value.EndKind).HasColumnName("end_kind").HasConversion<string>().HasMaxLength(EnumMaxLength);
        row.Property(value => value.OutOfSchedule).HasColumnName("out_of_schedule");
        row.Property(value => value.ExtendedMinutes).HasColumnName("extended_minutes");
        row.Property(value => value.EndedAt).HasColumnName("ended_at");
        row.Property(value => value.EndReason).HasColumnName("end_reason").HasConversion<string>().HasMaxLength(EnumMaxLength);
        row.Ignore(value => value.IsOpen);
        row.Ignore(value => value.AutomaticEndReason);

        // A lo sumo un turno abierto por membresía (§4.6).
        row.HasIndex(value => new { value.TenantId, value.MemberId }, OpenIndex).IsUnique().HasFilter("ended_at IS NULL");
        // El cierre automático sólo mira abiertos por vencimiento (§5.2): el costo crece con los turnos que vencen, no con las bodegas.
        row.HasIndex(value => value.EndsAt, "IX_operator_shifts_due").HasFilter("ended_at IS NULL");
        // La lista del supervisor y «Mi día» cortan por el día al que pertenece el turno (decisión 3).
        row.HasIndex(value => new { value.TenantId, value.WarehouseId, value.BusinessDay }, "IX_operator_shifts_day");

        ConfigureExtension(modelBuilder);
    }

    // Spec 2026-12-01 §4.8 (migración AddOperatorShiftExtensions): las extensiones del turno, inmutables. Sin navegación desde el turno: el
    // dominio no las necesita para extender (el turno ya guarda ends_at y extended_minutes) y la lectura del supervisor las pide aparte.
    private static void ConfigureExtension(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<OperatorShiftExtension>();
        row.ToTable(OperatorShiftExtensionsTable, Schema, table => table.HasCheckConstraint("CK_operator_shift_extensions_minutes", "minutes > 0"));
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(value => value.TenantId).HasColumnName("tenant_id");
        // La membresía (Tenancy): referencia blanda, otro esquema. Está en WmsUserReferenceProbe.
        row.Property(value => value.MemberId).HasColumnName("member_id");
        row.Property(value => value.OperatorShiftId).HasColumnName("operator_shift_id");
        row.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        row.Property(value => value.Minutes).HasColumnName("minutes").HasColumnType("smallint");
        row.Property(value => value.PreviousEndsAt).HasColumnName("previous_ends_at");
        row.Property(value => value.NewEndsAt).HasColumnName("new_ends_at");
        row.Property(value => value.DeviceId).HasColumnName("device_id").HasMaxLength(Domain.Tasks.WarehouseTask.DeviceIdMaxLength);
        row.HasOne<OperatorShift>()
            .WithMany()
            .HasForeignKey(value => value.OperatorShiftId)
            .HasConstraintName("FK_operator_shift_extensions_shift")
            .OnDelete(DeleteBehavior.Cascade);
        row.HasIndex(value => new { value.OperatorShiftId, value.OccurredAt }, "IX_operator_shift_extensions_shift");
    }
}

/// <summary>
/// Los <c>end_kind</c> y <c>end_reason</c> que este build sabe leer (spec 2026-12-01 §4.8, como <see cref="KnownAvailabilityValues"/>): un
/// pod más nuevo puede escribir un valor que éste no conoce, y materializarlo lanzaría. Toda lectura de turnos pasa por aquí. <b>No quites el
/// filtro.</b>
/// </summary>
internal static class KnownShiftValues
{
    public static readonly ShiftEndKind[] EndKinds = Enum.GetValues<ShiftEndKind>();

    public static readonly ShiftEndReason[] EndReasons = Enum.GetValues<ShiftEndReason>();
}
