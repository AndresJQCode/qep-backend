using System.Text.Json;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) §3.3, §3.4: los 422 con datos extra y los valores que viajan por nombre.</summary>
public sealed class IntelligenceErrorsTests
{
    [Fact]
    public void BlockedExceptionCarriesTheFindings()
    {
        var zone = Guid.NewGuid();
        var findings = new[]
        {
            new DiagnosisFinding(
                DiagnosisCodes.NoOperatorForZone,
                DiagnosisSeverity.Blocking,
                6,
                new Dictionary<string, object?> { ["zoneLocationId"] = zone, ["zoneCode"] = "PICK" }),
        };

        var exception = new OperatingProfileBlockedException(findings);

        Assert.Equal("wms.operating_profile.has_blocking_findings", exception.Code);
        var json = JsonSerializer.Serialize(exception.ProblemExtensions, JsonSerializerOptions.Web);
        Assert.Equal(
            "{\"findings\":[{\"code\":\"no_operator_for_zone\",\"severity\":\"Blocking\",\"step\":6,"
            + "\"params\":{\"zoneLocationId\":\"" + zone + "\",\"zoneCode\":\"PICK\"},\"group\":\"InsufficientCapacity\"}]}",
            json);
    }

    [Fact]
    public void TooLargeCarriesTheLimits()
    {
        var exception = new SimulationTooLargeException(5001, null, 5000, 50000);

        Assert.Equal("wms.simulation.too_large", exception.Code);
        Assert.Equal(5001, exception.ProblemExtensions["orders"]);
        Assert.Null(exception.ProblemExtensions["lines"]);
        Assert.Equal(5000, exception.ProblemExtensions["maxOrders"]);
        Assert.Equal(50000, exception.ProblemExtensions["maxLines"]);
        Assert.Equal("wms.simulation.no_history", WmsErrorCodes.SimulationNoHistory);
        Assert.Equal("wms.simulation.no_layout", WmsErrorCodes.SimulationNoLayout);
    }
}
