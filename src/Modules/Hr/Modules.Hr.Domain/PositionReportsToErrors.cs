namespace Modules.Hr.Domain;

/// <summary>
/// El único sitio que arma los dos 422 de «a quién reporta», con su mapa <c>errors</c>. Inexistente, archivado y de otro tenant
/// dicen lo mismo y sin el id, para no revelar que el cargo existe.
/// </summary>
public static class PositionReportsToErrors
{
    public const string Field = "reportsToId";

    public static HrDomainException Invalid() => Create(
        HrErrorCodes.PositionReportsToInvalid,
        "The position it reports to does not exist or is archived.",
        "El cargo al que reporta no existe o está archivado. Elige otro.");

    public static HrDomainException Cycle() => Create(
        HrErrorCodes.PositionReportsToCycle,
        "A position cannot report to itself or to one that depends on it.",
        "Un cargo no puede reportarse a sí mismo ni a uno que depende de él.");

    private static HrDomainException Create(string code, string message, string fieldMessage) =>
        new(code, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [Field] = [fieldMessage] });
}
