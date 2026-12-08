using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Lo que la pantalla del paso 9 no calcula: el resumen y los problemas por paso.</summary>
public sealed class DiagnosisDtoTests
{
    private static DiagnosisFinding Finding(string code, DiagnosisSeverity severity, int step) =>
        new(code, severity, step, new Dictionary<string, object?>());

    [Fact]
    public void TheDtoCountsBlockingWarningsAndStepIssues()
    {
        var outcome = new DiagnosisOutcome(
            [
                Finding(DiagnosisCodes.NoSortingZone, DiagnosisSeverity.Blocking, 5),
                Finding(DiagnosisCodes.LocationsOffRoute, DiagnosisSeverity.Warning, 1),
                Finding(DiagnosisCodes.ProductsWithoutMeasures, DiagnosisSeverity.Warning, 3),
                Finding(DiagnosisCodes.CutoffWithoutCarrier, DiagnosisSeverity.Info, 2),
            ],
            ["BatchSortAfter"]);

        var dto = OperatingProfileDiagnosisDto.Of(outcome);

        Assert.Equal(new DiagnosisSummaryDto(1, 3), dto.Summary);
        // El paso 2 sólo tiene un Info: no sale.
        Assert.Equal(
            [new DiagnosisStepIssuesDto(1, 1), new DiagnosisStepIssuesDto(3, 1), new DiagnosisStepIssuesDto(5, 1)], dto.Steps);
        Assert.Equal(["BatchSortAfter"], dto.UsableModes);
        Assert.True(dto.Blocking);
        Assert.Equal("MissingInformation", dto.Findings[0].Group);
    }

    [Fact]
    public void WithoutFindingsTheSummaryIsZeroAndThereAreNoSteps()
    {
        var dto = OperatingProfileDiagnosisDto.Of(new DiagnosisOutcome([], []));

        Assert.Equal(new DiagnosisSummaryDto(0, 0), dto.Summary);
        Assert.Empty(dto.Steps);
        Assert.Empty(dto.UsableModes);
        Assert.False(dto.Blocking);
    }
}
