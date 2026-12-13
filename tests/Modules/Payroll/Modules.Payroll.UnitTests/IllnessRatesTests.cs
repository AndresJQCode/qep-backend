using Modules.Payroll.Application;
using Modules.Payroll.UnitTests.Engine;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.UnitTests;

public sealed class IllnessRatesTests
{
    private sealed class SameValues(LegalValueSet set) : IPayrollLegalValues
    {
        public Task<LegalValueSet> ResolveAsync(DateOnly asOf, CancellationToken cancellationToken) => Task.FromResult(set);
    }

    [Fact]
    public async Task TheMissingRatesMessageSaysWhatIsMissingAndWhereToLoadIt()
    {
        var legal = EngineTestData.ForDate(new DateOnly(2026, 11, 16)) with
        {
            GeneralIllnessFirst90DaysRate = null,
            GeneralIllnessAfter90DaysRate = null,
        };

        var exception = await Assert.ThrowsAsync<PayrollDomainException>(() =>
            IllnessRates.CompleteAsync(legal, new SameValues(legal), TestContext.Current.CancellationToken));

        Assert.Equal(
            "Faltan los porcentajes de incapacidad común (días 1 a 90 y días 91 a 180) vigentes al 16/11/2026. " +
            "El operador de la plataforma debe cargarlos en Valores legales.",
            exception.Message);
    }
}
