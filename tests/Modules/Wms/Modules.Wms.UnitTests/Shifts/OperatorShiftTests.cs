using Modules.Wms.Domain;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.6: el turno del operario copia lo que resolvió el calculador al abrir, conserva su fin (D-5) y se cierra una
/// sola vez con su motivo.</summary>
public sealed class OperatorShiftTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Warehouse = Guid.Parse("01900000-0000-7000-8000-0000000000aa");
    private static readonly Guid ScheduleShift = Guid.Parse("01900000-0000-7000-8000-0000000000bb");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 11, 10, 0, TimeSpan.Zero);

    private static OpenedShift Morning() =>
        new(ScheduleShift, "Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), new DateOnly(2026, 12, 1),
            new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), ShiftEndKind.Schedule, false);

    private static OpenedShift OutOfSchedule() =>
        new(null, null, null, null, new DateOnly(2026, 12, 1), Start.AddHours(10), ShiftEndKind.MaxDuration, true);

    [Fact]
    public void OpeningCopiesTheResolvedShift()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);

        Assert.NotEqual(Guid.Empty, shift.Id);
        Assert.Equal((Tenant, Member, Warehouse), (shift.TenantId, shift.MemberId, shift.WarehouseId));
        Assert.Equal(((Guid?)ScheduleShift, "Mañana", new DateOnly(2026, 12, 1)), (shift.ScheduleShiftId, shift.ShiftName, shift.BusinessDay));
        Assert.Equal(Start, shift.StartedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), shift.ScheduledEndsAt);
        Assert.Equal(shift.ScheduledEndsAt, shift.EndsAt);
        Assert.Equal((ShiftEndKind.Schedule, false, 0), (shift.EndKind, shift.OutOfSchedule, shift.ExtendedMinutes));
        Assert.True(shift.IsOpen);
        Assert.Null(shift.EndedAt);
        Assert.Null(shift.EndReason);
    }

    [Fact]
    public void OutOfScheduleKeepsTheMarkAndNoName()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start);

        Assert.Equal(((Guid?)null, (string?)null, true, ShiftEndKind.MaxDuration), (shift.ScheduleShiftId, shift.ShiftName, shift.OutOfSchedule, shift.EndKind));
    }

    [Fact]
    public void ClosesAtAddsTheGraceOnlyForScheduleAndWarnsFifteenMinutesBefore()
    {
        var morning = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var outside = OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), morning.ClosesAt(30));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 15, 0, TimeSpan.Zero), morning.WarnAt(30));
        Assert.Equal(Start.AddHours(10), outside.ClosesAt(30));
        Assert.False(morning.IsDue(new DateTimeOffset(2026, 12, 1, 19, 29, 59, TimeSpan.Zero), 30));
        Assert.True(morning.IsDue(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), 30));
    }

    [Fact]
    public void ClosingRecordsTheReason()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var at = new DateTimeOffset(2026, 12, 1, 19, 31, 0, TimeSpan.Zero);

        Assert.True(shift.Close(at, ShiftEndReason.ShiftEnd));
        Assert.False(shift.Close(at.AddMinutes(5), ShiftEndReason.Operator));

        Assert.False(shift.IsOpen);
        Assert.Equal(((DateTimeOffset?)at, (ShiftEndReason?)ShiftEndReason.ShiftEnd), (shift.EndedAt, shift.EndReason));
    }

    // Spec §4.6 (S3): «Seguir trabajando» sólo vale en la ventana del aviso; un toque accidental a las 08:00 no regala horas.
    [Fact]
    public void ExtensionBeforeWarnAtIsRejected()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var warnAt = shift.WarnAt(30);

        var error = Assert.Throws<WmsDomainException>(() => shift.Extend(shift.EndsAt, "device-1", warnAt.AddSeconds(-1), 30));

        Assert.Equal(WmsErrorCodes.ShiftExtensionNotDue, error.Code);
        Assert.Equal((shift.ScheduledEndsAt, 0), (shift.EndsAt, shift.ExtendedMinutes));
    }

    [Fact]
    public void ExtensionAtOrAfterTheCloseIsNotOpen()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var closed = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        closed.Close(shift.WarnAt(30), ShiftEndReason.Operator);

        Assert.Equal(
            WmsErrorCodes.ShiftNotOpen,
            Assert.Throws<WmsDomainException>(() => shift.Extend(shift.EndsAt, "device-1", shift.ClosesAt(30), 30)).Code);
        Assert.Equal(
            WmsErrorCodes.ShiftNotOpen,
            Assert.Throws<WmsDomainException>(() => closed.Extend(closed.EndsAt, "device-1", closed.WarnAt(30), 30)).Code);
    }

    // Otro celular o un doble toque ya extendió: el endsAt que mostró la app ya no es el vigente y no se hace nada (sin 412, sin 422).
    [Fact]
    public void ExtensionWithAStaleEndsAtDoesNothing()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var shown = shift.EndsAt;
        var first = shift.Extend(shown, "device-1", shift.WarnAt(30), 30);

        var second = shift.Extend(shown, "device-2", shift.WarnAt(30).AddSeconds(5), 30);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal((shown.AddMinutes(60), 60), (shift.EndsAt, shift.ExtendedMinutes));
    }

    // El nuevo cierre vuelve a sumar la tolerancia (turno del horario) y el aviso vuelve a 15 min antes; la extensión dice quién, cuándo y
    // cuánto.
    [Fact]
    public void ExtensionAddsTheGraceAgain()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var at = shift.WarnAt(30).AddMinutes(2);

        var extension = shift.Extend(shift.EndsAt, " device-1 ", at, 30)!;

        var newEnds = new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal((newEnds, newEnds.AddMinutes(30), newEnds.AddMinutes(15)), (shift.EndsAt, shift.ClosesAt(30), shift.WarnAt(30)));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), shift.ScheduledEndsAt);
        Assert.Equal((shift.Id, Tenant, Member), (extension.OperatorShiftId, extension.TenantId, extension.MemberId));
        Assert.Equal((at, 60, "device-1"), (extension.OccurredAt, extension.Minutes, extension.DeviceId));
        Assert.Equal((shift.ScheduledEndsAt, newEnds), (extension.PreviousEndsAt, extension.NewEndsAt));
        Assert.NotEqual(Guid.Empty, extension.Id);
    }

    [Fact]
    public void ExtendingAMaxDurationShiftAddsNoGrace()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start);

        shift.Extend(shift.EndsAt, "device-1", shift.WarnAt(30), 30);

        Assert.Equal((Start.AddHours(11), Start.AddHours(11)), (shift.EndsAt, shift.ClosesAt(30)));
    }

    [Fact]
    public void TheAutomaticReasonFollowsHowTheEndWasFixed()
    {
        Assert.Equal(ShiftEndReason.ShiftEnd, OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start).AutomaticEndReason);
        Assert.Equal(ShiftEndReason.MaxDuration, OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start).AutomaticEndReason);
    }
}
