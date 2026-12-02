using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Availability;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-11-30 §4.5 (migración <c>AddOperatorAvailability</c>): el estado del operario y su historial. Enums como texto y
/// <c>version</c> como bigint, fijados a mano, como el resto del módulo. La FK de <c>warehouse_id</c> hacia <c>wms.warehouses</c>
/// (<see cref="WarehouseForeignKey"/>, <c>RESTRICT</c>) la crea la migración a mano: el dominio guarda la bodega como <see cref="Guid"/> y
/// la clave de <c>Warehouse</c> es un <c>WarehouseId</c>, así que EF no puede declararla (mismo criterio que las FKs internas del ledger).
/// Las bodegas no se borran hoy; si algún día se borran, el 23001 de esta FK hay que traducirlo en <c>WmsUnitOfWork</c>.
/// </summary>
internal static class OperatorAvailabilityModel
{
    public const string Table = "operator_availability";
    public const string EventsTable = "operator_availability_events";
    public const string WarehouseForeignKey = "FK_operator_availability_warehouse";

    private const string Schema = WmsDbContext.Schema;
    private const int EnumMaxLength = 16;

    // Los mismos valores que los enums: un valor nuevo es una migración (el CHECK) y su entrada en KnownAvailabilityValues lo cubre solo.
    private const string States = "'Available','Paused','OffShift'";
    private const string Reasons = "'Meal','Meeting','Break','Other','Inactivity'";

    public static void Configure(ModelBuilder modelBuilder)
    {
        ConfigureState(modelBuilder);
        ConfigureEvent(modelBuilder);
    }

    private static void ConfigureState(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<OperatorAvailability>();
        row.ToTable(Table, Schema, table =>
        {
            table.HasCheckConstraint("CK_operator_availability_state", $"state IN ({States})");
            // Paused ⇔ motivo, y el motivo entre los fijos (spec §4.3).
            table.HasCheckConstraint(
                "CK_operator_availability_pause",
                $"(state = 'Paused') = (pause_reason IS NOT NULL) AND (pause_reason IS NULL OR pause_reason IN ({Reasons}))");
        });
        row.HasKey(value => new { value.TenantId, value.MemberId }).HasName("PK_operator_availability");
        row.Property(value => value.TenantId).HasColumnName("tenant_id");
        // La membresía (Tenancy): referencia blanda, otro esquema.
        row.Property(value => value.MemberId).HasColumnName("member_id");
        row.Property(value => value.State).HasColumnName("state").HasConversion<string>().HasMaxLength(EnumMaxLength);
        row.Property(value => value.PauseReason).HasColumnName("pause_reason").HasConversion<string>().HasMaxLength(EnumMaxLength);
        row.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        row.Property(value => value.DeviceId).HasColumnName("device_id").HasMaxLength(OperatorAvailability.DeviceIdMaxLength);
        row.Property(value => value.ChangedAt).HasColumnName("changed_at");
        row.Property(value => value.ShiftStartedAt).HasColumnName("shift_started_at");
        row.Property(value => value.SignalSeenAt).HasColumnName("signal_seen_at");
        row.Property(value => value.SignalLostAt).HasColumnName("signal_lost_at");
        // Token de concurrencia además del candado del operario: un camino que guarde sin el candado no pisa a otro en silencio.
        row.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        // El tablero de una bodega (spec §7.3).
        row.HasIndex(value => new { value.TenantId, value.WarehouseId }, "IX_operator_availability_warehouse");
    }

    // Sólo se insertan: es el historial que la productividad leerá.
    private static void ConfigureEvent(ModelBuilder modelBuilder)
    {
        var history = modelBuilder.Entity<OperatorAvailabilityEvent>();
        history.ToTable(EventsTable, Schema, table =>
        {
            table.HasCheckConstraint("CK_operator_availability_events_state", $"state IN ({States})");
            table.HasCheckConstraint(
                "CK_operator_availability_events_pause",
                $"(state = 'Paused') = (pause_reason IS NOT NULL) AND (pause_reason IS NULL OR pause_reason IN ({Reasons}))");
            table.HasCheckConstraint("CK_operator_availability_events_source", "source IN ('Operator','System')");
        });
        history.HasKey(value => value.Id);
        history.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        history.Property(value => value.TenantId).HasColumnName("tenant_id");
        history.Property(value => value.MemberId).HasColumnName("member_id");
        history.Property(value => value.State).HasColumnName("state").HasConversion<string>().HasMaxLength(EnumMaxLength);
        history.Property(value => value.PauseReason).HasColumnName("pause_reason").HasConversion<string>().HasMaxLength(EnumMaxLength);
        // Sin FK: es historia y no debe impedir nada.
        history.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        history.Property(value => value.DeviceId).HasColumnName("device_id").HasMaxLength(OperatorAvailability.DeviceIdMaxLength);
        history.Property(value => value.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(EnumMaxLength);
        history.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        history.HasIndex(value => new { value.TenantId, value.MemberId, value.OccurredAt }, "IX_operator_availability_events_member");
    }
}

/// <summary>
/// Los estados y motivos que este build sabe leer (spec §4.5, como <see cref="KnownTaskValues"/>): un pod más nuevo puede escribir un
/// valor que éste no conoce, y materializarlo lanzaría. Toda lectura de filas pasa por aquí. <b>No quites el filtro.</b>
/// </summary>
internal static class KnownAvailabilityValues
{
    public static readonly OperatorAvailabilityState[] States = Enum.GetValues<OperatorAvailabilityState>();

    public static readonly PauseReason[] Reasons = Enum.GetValues<PauseReason>();

    public static readonly AvailabilitySource[] Sources = Enum.GetValues<AvailabilitySource>();
}
