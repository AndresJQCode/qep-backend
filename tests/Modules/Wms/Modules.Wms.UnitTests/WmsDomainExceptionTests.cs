using BuildingBlocks.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain;

namespace Modules.Wms.UnitTests;

public sealed class WmsDomainExceptionTests
{
    [Fact]
    public void FieldErrorsAreEmptyUnlessGiven()
    {
        var plain = new WmsDomainException("wms.some.code", "mensaje");
        var wrapping = new WmsDomainException("wms.some.code", "mensaje", new InvalidOperationException("causa"));
        Assert.Empty(Assert.IsAssignableFrom<IHasFieldErrors>(plain).FieldErrors);
        Assert.Empty(((IHasFieldErrors)wrapping).FieldErrors);

        var errors = new Dictionary<string, string[]> { ["profile.cutoffTimes[1]"] = ["Va en formato HH:mm."] };
        var withFields = new WmsDomainException(WmsErrorCodes.OperatingProfileInvalid, "mensaje", errors);

        Assert.Equal(WmsErrorCodes.OperatingProfileInvalid, withFields.Code);
        Assert.Equal("wms.operating_profile.invalid", withFields.Code);
        Assert.Equal(errors, ((IHasFieldErrors)withFields).FieldErrors);
        Assert.Equal("wms.operating_profile.cutoff_duplicated", WmsErrorCodes.OperatingProfileCutoffDuplicated);
        Assert.Equal("wms.operating_profile.goals_incomplete", WmsErrorCodes.OperatingProfileGoalsIncomplete);
        Assert.Equal("wms.operating_profile.version_not_found", WmsErrorCodes.OperatingProfileVersionNotFound);
    }

    [Fact]
    public void TheNotFoundForAVersionCarriesItsCode()
    {
        var error = WmsNotFound.OperatingProfileVersion(7);

        Assert.Equal(WmsErrorCodes.OperatingProfileVersionNotFound, error.Code);
    }
}
