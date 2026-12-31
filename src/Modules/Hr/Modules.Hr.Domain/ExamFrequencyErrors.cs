namespace Modules.Hr.Domain;

/// <summary>El único sitio que arma el 422 de una periodicidad fuera de rango.</summary>
public static class ExamFrequencyErrors
{
    public const string Field = "examFrequencyMonths";

    /// <param name="markField">
    /// Con <c>true</c> lleva el mapa <c>errors</c>, para las pantallas donde la periodicidad es un campo del formulario; la ruta propia
    /// de la periodicidad responde sin él.
    /// </param>
    public static HrDomainException OutOfRange(bool markField = false) => new(
        HrErrorCodes.ExamFrequencyInvalid,
        $"The exam frequency must be between {Position.MinExamFrequencyMonths} and {Position.MaxExamFrequencyMonths} months.",
        markField
            ? new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [Field] = [$"La periodicidad va de {Position.MinExamFrequencyMonths} a {Position.MaxExamFrequencyMonths} meses."],
            }
            : null);
}
