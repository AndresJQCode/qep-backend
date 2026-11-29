using Modules.Wms.Domain.Control;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests.Control;

public sealed class KnownIncidentValuesTests
{
    [Fact]
    public void KnownIncidentValuesCoverEveryType()
    {
        Assert.Equal(Enum.GetValues<IncidentType>().Order(), KnownIncidentValues.Types.Order());
        Assert.Equal(Enum.GetNames<IncidentType>().Order(StringComparer.Ordinal), KnownIncidentValues.TypeNames.Order(StringComparer.Ordinal));
        Assert.Contains(nameof(IncidentType.LocationFull), KnownIncidentValues.TypeNames);
        Assert.Contains(nameof(IncidentType.QtyMismatch), KnownIncidentValues.TypeNames);
    }

    [Fact]
    public void KnownIncidentValuesCoverEveryResolution()
    {
        Assert.Equal(Enum.GetValues<IncidentResolution>().Order(), KnownIncidentValues.Resolutions.Order());
        Assert.Equal(
            Enum.GetNames<IncidentResolution>().Order(StringComparer.Ordinal), KnownIncidentValues.ResolutionNames.Order(StringComparer.Ordinal));
    }
}
