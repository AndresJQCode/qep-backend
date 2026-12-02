using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.2: el 422 <c>validation.failed</c> de <c>PUT /settings/assignment</c> y sus claves en <c>errors</c>.</summary>
public sealed class UpdateAssignmentSettingsValidatorTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static string[] ErrorsOf(int? signal, int? inactivity, params (string? Type, string? Mode)[] modes) =>
    [
        .. new UpdateAssignmentSettingsValidator()
            .Validate(new UpdateAssignmentSettingsCommand(
                Tenant, [.. modes.Select(mode => new AssignmentModeRequest(mode.Type, mode.Mode))], signal, inactivity, 3))
            .Errors.Select(error => error.PropertyName)
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void AValidBodyHasNoErrors() => Assert.Empty(ErrorsOf(10, 30, ("Putaway", "Automatic"), ("Count", "Manual")));

    [Fact]
    public void EverythingIsOptional() => Assert.Empty(ErrorsOf(null, null));

    [Theory]
    [InlineData("Teleport")]
    [InlineData("move")]
    [InlineData("")]
    [InlineData(null)]
    public void AnUnknownTypeNamesItsIndex(string? type) =>
        Assert.Equal(["assignmentModes[1].type"], ErrorsOf(null, null, ("Move", "Free"), (type, "Free")));

    [Fact]
    public void ARepeatedTypeNamesTheRepetition() =>
        Assert.Equal(["assignmentModes[2].type"], ErrorsOf(null, null, ("Move", "Free"), ("Count", "Free"), ("Move", "Manual")));

    [Theory]
    [InlineData("Auto")]
    [InlineData("free")]
    [InlineData(null)]
    public void AnUnknownModeNamesItsIndex(string? mode) => Assert.Equal(["assignmentModes[0].mode"], ErrorsOf(null, null, ("Move", mode)));

    [Theory]
    [InlineData(1, 30, "signalLostMinutes")]
    [InlineData(61, 30, "signalLostMinutes")]
    [InlineData(10, 4, "inactivityMinutes")]
    [InlineData(10, 241, "inactivityMinutes")]
    public void AThresholdOutOfRangeNamesItsField(int signal, int inactivity, string field) => Assert.Equal([field], ErrorsOf(signal, inactivity));
}
