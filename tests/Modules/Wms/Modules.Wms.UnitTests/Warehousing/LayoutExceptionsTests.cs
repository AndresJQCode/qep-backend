using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (mesa de trabajo) criterio 7: el 422 de código de una mesa conserva su código y dice qué mesa lo causó.</summary>
public sealed class LayoutExceptionsTests
{
    [Fact]
    public void AStationCodeErrorKeepsTheCodeAndNamesTheElement()
    {
        var cause = new WmsDomainException(WmsErrorCodes.LocationCodeTaken, "taken");

        var error = new LayoutStationLocationCodeException(WmsErrorCodes.LocationCodeTaken, 2, null, "Mesa 3", "PACK-1", cause);

        Assert.Equal("wms.location.code_taken", error.Code);
        Assert.Same(cause, error.InnerException);
        AssertExtensions(error, 2, null, "Mesa 3", "PACK-1");
    }

    [Fact]
    public void AStationCodeErrorAlsoCarriesTheInvalidCode()
    {
        var elementId = Guid.NewGuid();
        var cause = new WmsDomainException(WmsErrorCodes.LocationCodeInvalid, "invalid");

        var error = new LayoutStationLocationCodeException(WmsErrorCodes.LocationCodeInvalid, 0, elementId, "Mesa 1", "pack 3", cause);

        Assert.Equal("wms.location.code_invalid", error.Code);
        Assert.Same(cause, error.InnerException);
        AssertExtensions(error, 0, elementId, "Mesa 1", "pack 3");
    }

    [Fact]
    public void AStationCodeErrorRejectsAnyOtherCode()
    {
        var cause = new WmsDomainException(WmsErrorCodes.LayoutOverlap, "overlap");

        Assert.Throws<ArgumentException>(
            () => new LayoutStationLocationCodeException(WmsErrorCodes.LayoutOverlap, 0, null, "Mesa 1", "PACK-1", cause));
    }

    private static void AssertExtensions(
        LayoutStationLocationCodeException error, int elementIndex, Guid? elementId, string elementName, string locationCode) =>
        Assert.Equal(
            new Dictionary<string, object?>
            {
                ["elementIndex"] = elementIndex,
                ["elementId"] = elementId,
                ["elementName"] = elementName,
                ["locationCode"] = locationCode,
            },
            error.ProblemExtensions);
}
