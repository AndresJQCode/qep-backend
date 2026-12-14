using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>Ausencias en memoria para las pruebas puras: datos ficticios, sin base.</summary>
internal static class AbsenceTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    public static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000a0001");
    public static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000a0002");
    public static readonly Guid Employee = Guid.Parse("01900000-0000-7000-8000-0000000a0003");

    public static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static Absence Make(
        string start,
        string end,
        AbsenceType type = AbsenceType.GeneralIllness,
        Absence? extensionOf = null,
        decimal? previousIbc = null,
        string? notes = null,
        AbsenceId? id = null,
        GeneralIllnessTopUpChoice topUpChoice = GeneralIllnessTopUpChoice.CompanyPolicy,
        string? topUpReason = null) =>
        Absence.Create(
            id ?? AbsenceId.New(), Tenant, Company, Employee, type, D(start), D(end), extensionOf?.Id, previousIbc, notes, Now,
            topUpChoice, topUpReason);
}
