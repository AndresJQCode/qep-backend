namespace Modules.Hr.Domain;

public sealed class Position : OrganizationSetting
{
    private Position()
    {
    }

    public PositionId Id { get; private set; }

    /// <summary>A qué cargo reporta; <c>null</c> es que no reporta a ninguno. Las reglas del árbol las aplica <see cref="PositionTree"/>.</summary>
    public PositionId? ReportsToId { get; private set; }

    /// <summary>
    /// How often the periodic medical exam is due for whoever holds this position (spec 2026-11-23 §5.2), from 1 to 36 months;
    /// <c>null</c> means the position carries no periodic exam.
    /// </summary>
    public int? ExamFrequencyMonths { get; private set; }

    public const int MinExamFrequencyMonths = 1;

    public const int MaxExamFrequencyMonths = 36;

    public static Position Create(
        PositionId id, Guid tenantId, string name, DateTimeOffset now, PositionId? reportsToId = null, int? examFrequencyMonths = null)
    {
        EnsureExamFrequency(examFrequencyMonths);
        var setting = new Position { Id = id, ReportsToId = reportsToId, ExamFrequencyMonths = examFrequencyMonths };
        setting.Initialize(tenantId, name, now);
        return setting;
    }

    /// <summary>Cambia todo de una vez: la versión sube una sola vez.</summary>
    public void Update(string name, PositionId? reportsToId, int? examFrequencyMonths, DateTimeOffset now)
    {
        EnsureExamFrequency(examFrequencyMonths);
        SetName(name);
        ReportsToId = reportsToId;
        ExamFrequencyMonths = examFrequencyMonths;
        Touch(now);
    }

    public void SetExamFrequency(int? months, DateTimeOffset now)
    {
        EnsureExamFrequency(months);
        ExamFrequencyMonths = months;
        Touch(now);
    }

    private static void EnsureExamFrequency(int? months)
    {
        if (months is < MinExamFrequencyMonths or > MaxExamFrequencyMonths)
        {
            throw new HrDomainException(
                HrErrorCodes.ExamFrequencyInvalid,
                $"The exam frequency must be between {MinExamFrequencyMonths} and {MaxExamFrequencyMonths} months.");
        }
    }
}
