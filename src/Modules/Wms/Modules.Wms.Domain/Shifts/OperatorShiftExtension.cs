namespace Modules.Wms.Domain.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.6 (S3): una extensión del turno («Seguir trabajando»), inmutable (<c>wms.operator_shift_extensions</c>). Es la traza que
/// pide la decisión 4: quién (<see cref="MemberId"/>, la membresía), cuándo (<see cref="OccurredAt"/>, hora del servidor) y cuánto
/// (<see cref="Minutes"/>), visible para el supervisor. Sin auditoría aparte: este registro es la auditoría. La crea
/// <see cref="OperatorShift.Extend"/>.
/// </summary>
public sealed class OperatorShiftExtension
{
    private OperatorShiftExtension()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>La membresía (Tenancy); entra en <c>WmsUserReferenceProbe</c>.</summary>
    public Guid MemberId { get; private set; }

    public Guid OperatorShiftId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public int Minutes { get; private set; }

    public DateTimeOffset PreviousEndsAt { get; private set; }

    public DateTimeOffset NewEndsAt { get; private set; }

    /// <summary>El dispositivo desde donde se pidió, recortado.</summary>
    public string DeviceId { get; private set; } = string.Empty;

    internal static OperatorShiftExtension Record(
        OperatorShift shift, DateTimeOffset occurredAt, int minutes, DateTimeOffset previousEndsAt, string deviceId) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = shift.TenantId,
            MemberId = shift.MemberId,
            OperatorShiftId = shift.Id,
            OccurredAt = occurredAt,
            Minutes = minutes,
            PreviousEndsAt = previousEndsAt,
            NewEndsAt = shift.EndsAt,
            DeviceId = deviceId,
        };
}
