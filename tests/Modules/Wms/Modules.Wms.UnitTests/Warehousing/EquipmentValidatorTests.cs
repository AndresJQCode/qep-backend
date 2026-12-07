using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class EquipmentValidatorTests
{
    private static readonly CreateEquipmentCommand Valid = new(
        Guid.NewGuid(), Guid.NewGuid(), "CP-01", "Carro 1", Guid.NewGuid(), 1, null, null, null, null, null, null,
        null, null, "Active", null);

    private static ValidationResult Validate(CreateEquipmentCommand command) => new CreateEquipmentValidator().Validate(command);

    private static ValidationResult ValidateUpdate(CreateEquipmentCommand command) =>
        new UpdateEquipmentValidator().Validate(new UpdateEquipmentCommand(
            command.TenantId, command.WarehouseId, Guid.NewGuid(), command.Code, command.Name, command.TypeId, command.Quantity,
            command.MaxWeightKg, command.MaxVolumeL, command.LengthCm, command.WidthCm, command.HeightCm, command.Compartments,
            command.Restrictions, command.PickingModes, command.Status, command.BasePosition, 1));

    private static void AssertField(ValidationResult result, string property) =>
        Assert.Contains(result.Errors, error => error.PropertyName == property);

    [Fact]
    public void AValidCommandPassesInBothUseCases()
    {
        Assert.True(Validate(Valid).IsValid);
        Assert.True(ValidateUpdate(Valid).IsValid);
        var full = Valid with
        {
            MaxWeightKg = 999_999_999.999m, MaxVolumeL = 999_999_999.999m, LengthCm = 9_999_999.99m, WidthCm = 1, HeightCm = 1,
            Compartments = 999, Quantity = 9999, Restrictions = ["NoFragile", "NoFragile"], PickingModes = ["SingleOrder"],
            BasePosition = new EquipmentBasePositionDto(999_999.999m, 0, 359.99m),
        };
        Assert.True(Validate(full).IsValid);
        Assert.True(ValidateUpdate(full).IsValid);
    }

    [Fact]
    public void AnEmptyOrTooLongTypeNameIsAFieldErrorOnName()
    {
        foreach (var name in new[] { string.Empty, "  ", new string('N', 81) })
        {
            AssertField(Validate(Valid with { Name = name }), "Name");
            AssertField(ValidateUpdate(Valid with { Name = name }), "Name");
        }

        var typeCommand = new CreateEquipmentTypeCommand(Guid.NewGuid(), string.Empty);
        AssertField(new CreateEquipmentTypeValidator().Validate(typeCommand), "Name");
        AssertField(new UpdateEquipmentTypeValidator().Validate(new UpdateEquipmentTypeCommand(Guid.NewGuid(), Guid.NewGuid(), new string('N', 81), 1)), "Name");
        Assert.True(new CreateEquipmentTypeValidator().Validate(typeCommand with { Name = " Canastilla " }).IsValid);
    }

    [Fact]
    public void ALowercaseCodeIsAcceptedAndACodeOutsideTheFormatIsAFieldErrorOnCode()
    {
        Assert.True(Validate(Valid with { Code = " cp-01 " }).IsValid);
        foreach (var code in new[] { string.Empty, "A B", "ÁB", "A/B", new string('A', 33) })
        {
            AssertField(Validate(Valid with { Code = code }), "Code");
            AssertField(ValidateUpdate(Valid with { Code = code }), "Code");
        }
    }

    [Fact]
    public void AnEmptyTypeIdIsAFieldErrorOnTypeId()
    {
        AssertField(Validate(Valid with { TypeId = Guid.Empty }), "TypeId");
        AssertField(ValidateUpdate(Valid with { TypeId = Guid.Empty }), "TypeId");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_000)]
    public void AQuantityOutsideOneToNineThousandNineHundredNinetyNineIsAFieldError(int quantity)
    {
        AssertField(Validate(Valid with { Quantity = quantity }), "Quantity");
        AssertField(ValidateUpdate(Valid with { Quantity = quantity }), "Quantity");
    }

    [Fact]
    public void NonPositiveOrOversizedMeasuresAreFieldErrors()
    {
        AssertField(Validate(Valid with { MaxWeightKg = 0 }), "MaxWeightKg");
        AssertField(Validate(Valid with { MaxWeightKg = 1_000_000_000m }), "MaxWeightKg");
        AssertField(Validate(Valid with { MaxVolumeL = -1 }), "MaxVolumeL");
        AssertField(Validate(Valid with { MaxVolumeL = 1_000_000_000m }), "MaxVolumeL");
        AssertField(Validate(Valid with { LengthCm = 0 }), "LengthCm");
        AssertField(Validate(Valid with { WidthCm = -5 }), "WidthCm");
        AssertField(Validate(Valid with { HeightCm = 10_000_000m }), "HeightCm");
        AssertField(Validate(Valid with { Compartments = 0 }), "Compartments");
        AssertField(Validate(Valid with { Compartments = 1000 }), "Compartments");
        AssertField(ValidateUpdate(Valid with { LengthCm = 0 }), "LengthCm");
    }

    [Fact]
    public void AnUnknownRestrictionIsAFieldErrorWithItsIndex()
    {
        var result = Validate(Valid with { Restrictions = ["nofragile", "NoFragile"] });

        AssertField(result, "Restrictions[0]");
        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "Restrictions[1]");
        AssertField(Validate(Valid with { Restrictions = ["1"] }), "Restrictions[0]");
        AssertField(ValidateUpdate(Valid with { Restrictions = ["NoFragile", "Nope"] }), "Restrictions[1]");
    }

    [Fact]
    public void AnUnknownPickingModeOrStatusIsAFieldError()
    {
        AssertField(Validate(Valid with { PickingModes = ["Wave"] }), "PickingModes[0]");
        AssertField(Validate(Valid with { Status = "active" }), "Status");
        AssertField(Validate(Valid with { Status = "0" }), "Status");
        AssertField(Validate(Valid with { Status = string.Empty }), "Status");
        AssertField(ValidateUpdate(Valid with { Status = "Nope" }), "Status");
    }

    [Fact]
    public void ABasePositionOutsideItsRangesIsAFieldError()
    {
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(-1, 0, 0) }), "BasePosition.X");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(0, -1, 0) }), "BasePosition.Z");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(0, 0, 360) }), "BasePosition.RotationDeg");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(0, 0, -1) }), "BasePosition.RotationDeg");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(1_000_000m, 0, 0) }), "BasePosition.X");
        AssertField(ValidateUpdate(Valid with { BasePosition = new EquipmentBasePositionDto(0, 0, 360) }), "BasePosition.RotationDeg");
    }

    [Fact]
    public void ADecimalBeyondTheColumnScaleIsAFieldErrorBecausePostgresWouldRoundIt()
    {
        foreach (var command in new[]
        {
            Valid with { MaxWeightKg = 0.0001m }, Valid with { MaxWeightKg = 1.0005m },
            Valid with { MaxVolumeL = 0.0001m }, Valid with { MaxVolumeL = 1.0005m },
            Valid with { LengthCm = 0.001m }, Valid with { LengthCm = 1.005m },
            Valid with { WidthCm = 0.001m }, Valid with { HeightCm = 1.005m },
            Valid with { BasePosition = new EquipmentBasePositionDto(999_999.9995m, 0, 0) },
            Valid with { BasePosition = new EquipmentBasePositionDto(0, 0.0005m, 0) },
            Valid with { BasePosition = new EquipmentBasePositionDto(0, 0, 359.999m) },
        })
        {
            Assert.False(Validate(command).IsValid);
            Assert.False(ValidateUpdate(command).IsValid);
        }

        AssertField(Validate(Valid with { MaxWeightKg = 0.0001m }), "MaxWeightKg");
        AssertField(Validate(Valid with { MaxVolumeL = 1.0005m }), "MaxVolumeL");
        AssertField(Validate(Valid with { LengthCm = 1.005m }), "LengthCm");
        AssertField(Validate(Valid with { WidthCm = 1.005m }), "WidthCm");
        AssertField(Validate(Valid with { HeightCm = 1.005m }), "HeightCm");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(999_999.9995m, 0, 0) }), "BasePosition.X");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(0, 0.0005m, 0) }), "BasePosition.Z");
        AssertField(Validate(Valid with { BasePosition = new EquipmentBasePositionDto(0, 0, 359.999m) }), "BasePosition.RotationDeg");
    }

    [Fact]
    public void ValuesWithTheExactColumnScaleStillPass()
    {
        var command = Valid with
        {
            MaxWeightKg = 0.001m, MaxVolumeL = 12.345m, LengthCm = 0.01m, WidthCm = 1.25m, HeightCm = 9.99m,
            BasePosition = new EquipmentBasePositionDto(0.001m, 12.345m, 359.99m),
        };
        Assert.True(Validate(command).IsValid);
        Assert.True(ValidateUpdate(command).IsValid);
    }
}
