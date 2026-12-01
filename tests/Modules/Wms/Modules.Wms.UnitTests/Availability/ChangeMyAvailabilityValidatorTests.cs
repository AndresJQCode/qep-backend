using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.1: el 422 <c>validation.failed</c> de <c>PUT /me/availability</c> nombra el campo en camelCase.</summary>
public sealed class ChangeMyAvailabilityValidatorTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static string[] ErrorsOf(string state, string? reason = null, Guid? warehouse = null, string device = "zebra-01") =>
    [
        .. new ChangeMyAvailabilityValidator()
            .Validate(new ChangeMyAvailabilityCommand(Tenant, state, reason, warehouse, device))
            .Errors.Select(error => error.PropertyName)
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void AValidPauseHasNoErrors() => Assert.Empty(ErrorsOf("Paused", "Meal", Warehouse));

    [Fact]
    public void LeavingNeedsNoWarehouse() => Assert.Empty(ErrorsOf("OffShift"));

    [Theory]
    [InlineData("NoSignal")]
    [InlineData("available")]
    [InlineData("")]
    [InlineData("1")]
    public void AnUnknownStateIsAStateError(string state) => Assert.Equal(["state"], ErrorsOf(state, null, Warehouse));

    [Fact]
    public void APauseWithoutAReasonIsAReasonError() => Assert.Equal(["pauseReason"], ErrorsOf("Paused", null, Warehouse));

    [Fact]
    public void AnUnknownReasonIsAReasonError() => Assert.Equal(["pauseReason"], ErrorsOf("Paused", "Lunch", Warehouse));

    [Theory]
    [InlineData("Available")]
    [InlineData("OffShift")]
    public void AReasonWithoutAPauseIsAReasonError(string state) => Assert.Equal(["pauseReason"], ErrorsOf(state, "Meal", Warehouse));

    [Theory]
    [InlineData("Available")]
    [InlineData("Paused")]
    public void StayingInTheShiftNeedsAWarehouse(string state) =>
        Assert.Contains("warehouseId", ErrorsOf(state, state == "Paused" ? "Break" : null));

    [Fact]
    public void AnEmptyWarehouseIsAWarehouseError() => Assert.Equal(["warehouseId"], ErrorsOf("Available", null, Guid.Empty));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("01234567890123456789012345678901234567890123456789012345678901234")]
    public void ABadDeviceIsADeviceError(string device) => Assert.Equal(["deviceId"], ErrorsOf("Available", null, Warehouse, device));
}
