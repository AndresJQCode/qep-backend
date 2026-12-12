using BuildingBlocks.Domain.TimeZones;

namespace Bootstrapper.UnitTests.TimeZones;

/// <summary>La zona IANA que comparten Tenancy, Wms y Cotizaciones: sólo pasa un id IANA, y los datos de zona dañados del sistema no revientan.</summary>
public sealed class IanaTimeZoneTests
{
    [Fact]
    public void AnIanaIdIsNormalizedToTheSystemId()
    {
        Assert.True(IanaTimeZone.TryNormalize(" America/Bogota ", out var id));
        Assert.Equal("America/Bogota", id);
    }

    [Fact]
    public void AWindowsIdIsRejected() =>
        Assert.False(IanaTimeZone.TryNormalize("SA Pacific Standard Time", out _));

    [Fact]
    public void AnUnknownIdIsRejected() =>
        Assert.False(IanaTimeZone.TryNormalize("Marte/Olimpo", out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void BlankIsRejected(string? value) =>
        Assert.False(IanaTimeZone.TryNormalize(value, out _));

    // El borde del sistema: datos de zona corruptos no se pueden provocar de forma portable.
    [Fact]
    public void CorruptTimeZoneDataIsRejected()
    {
        var accepted = IanaTimeZone.TryNormalize(
            "America/Bogota", out _, _ => throw new InvalidTimeZoneException("corrupt"));

        Assert.False(accepted);
    }
}
