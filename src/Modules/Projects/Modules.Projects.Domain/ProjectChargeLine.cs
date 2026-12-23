namespace Modules.Projects.Domain;

/// <summary>
/// Una hora cobrada, congelada al confirmar el cobro (spec 2026-12-23, tarjeta 651). Vive fuera del agregado <see cref="ProjectCharge"/>, como
/// <see cref="TimeEntry"/> fuera de <see cref="Project"/>: la lista de cobros, la factura y el pago no la usan. Nace en
/// <see cref="ProjectCharge.Confirm"/> y no cambia. No tiene llave foránea a la hora: anulado el cobro la hora se puede borrar y la línea queda como
/// historial. El nombre de la persona se resuelve al leer y el de la fase sale de <see cref="ProjectCharge.Phases"/>.
/// </summary>
public sealed class ProjectChargeLine
{
    public const int StoryTitleMaxLength = ProjectStory.TitleMaxLength;

    public const int RoleNameMaxLength = ProjectRole.NameMaxLength;

    public const int ServiceTypeNameMaxLength = ServiceType.NameMaxLength;

    private ProjectChargeLine()
    {
    }

    public Guid ChargeId { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TimeEntryId { get; private set; }

    public Guid StoryId { get; private set; }

    public int StoryNumber { get; private set; }

    public string StoryTitle { get; private set; } = string.Empty;

    public Guid? EpicId { get; private set; }

    public Guid MemberId { get; private set; }

    public Guid RoleId { get; private set; }

    public string RoleName { get; private set; } = string.Empty;

    public DateOnly Date { get; private set; }

    public int Minutes { get; private set; }

    public decimal HourlyRate { get; private set; }

    public ProjectRateSource RateSource { get; private set; }

    public Guid ServiceTypeId { get; private set; }

    public string ServiceTypeName { get; private set; } = string.Empty;

    public int TaxPercentage { get; private set; }

    public decimal Value { get; private set; }

    public bool Late { get; private set; }

    internal static ProjectChargeLine From(ProjectCharge charge, ChargeDraftLine line) =>
        new()
        {
            ChargeId = charge.Id,
            TenantId = charge.TenantId,
            TimeEntryId = line.Hour.EntryId,
            StoryId = line.Hour.StoryId,
            StoryNumber = line.Hour.StoryNumber,
            StoryTitle = line.Hour.StoryTitle,
            EpicId = line.Hour.EpicId,
            MemberId = line.Hour.MemberId,
            RoleId = line.RoleId,
            RoleName = line.RoleName,
            Date = line.Hour.Date,
            Minutes = line.Hour.Minutes,
            HourlyRate = line.HourlyRate,
            RateSource = line.RateSource,
            ServiceTypeId = line.ServiceType.Id,
            ServiceTypeName = line.ServiceType.Name,
            TaxPercentage = line.TaxPercentage,
            Value = line.Value,
            Late = line.Late,
        };

    /// <summary>La línea en la forma del cálculo, para leer un cobro confirmado por el mismo camino que un borrador. Siempre incluida.</summary>
    public ChargeDraftLine ToDraftLine() =>
        new(
            new ClaimedHour(TimeEntryId, StoryId, StoryNumber, StoryTitle, EpicId, MemberId, Date, Minutes, ServiceTypeId),
            RoleId,
            RoleName,
            HourlyRate,
            RateSource,
            new ChargeServiceType(ServiceTypeId, ServiceTypeName, TaxPercentage),
            TaxPercentage,
            Value,
            Late,
            Included: true);
}
