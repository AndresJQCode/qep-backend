using System.Globalization;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <summary>
/// Los dos porcentajes de la incapacidad común en la foto legal. Una foto tomada antes de que existieran no los trae: se buscan a la
/// fecha de ESA foto y sólo se agregan ellos (spec 2026-12-03, «Volver a liquidar»).
/// </summary>
internal static class IllnessRates
{
    /// <summary>The same instance if it already has both; 422 <c>payroll.legal_parameter.missing</c> if Hr has none for that date.</summary>
    public static async Task<LegalValueSet> CompleteAsync(
        LegalValueSet legal, IPayrollLegalValues legalValues, CancellationToken cancellationToken)
    {
        if (legal is { GeneralIllnessFirst90DaysRate: not null, GeneralIllnessAfter90DaysRate: not null })
        {
            return legal;
        }

        var current = await legalValues.ResolveAsync(legal.ResolvedAt, cancellationToken);
        var completed = legal with
        {
            GeneralIllnessFirst90DaysRate = legal.GeneralIllnessFirst90DaysRate ?? current.GeneralIllnessFirst90DaysRate,
            GeneralIllnessAfter90DaysRate = legal.GeneralIllnessAfter90DaysRate ?? current.GeneralIllnessAfter90DaysRate,
        };
        return completed is { GeneralIllnessFirst90DaysRate: not null, GeneralIllnessAfter90DaysRate: not null }
            ? completed
            : throw new PayrollDomainException(
                PayrollErrorCodes.LegalParameterMissing,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Faltan los porcentajes de incapacidad común (días 1 a 90 y días 91 a 180) vigentes al {legal.ResolvedAt:dd/MM/yyyy}. ") +
                "El operador de la plataforma debe cargarlos en Valores legales.");
    }
}
