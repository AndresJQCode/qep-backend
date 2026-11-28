using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>Spec 2026-11-28 §4: descartar pide un motivo de hasta 500 caracteres (422 <c>validation.failed</c> con el campo) y la bandeja
/// sólo filtra por un nombre exacto de estado.</summary>
public sealed class InventoryEventStopValidatorsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("The customer location was fixed by hand.", true)]
    public void TheReasonOfADiscardIsRequired(string? reason, bool valid)
    {
        var command = DiscardInventoryEventStopCommand.From(Tenant, Guid.CreateVersion7(), new DiscardInventoryEventStopRequest(reason));

        var result = new DiscardInventoryEventStopValidator().Validate(command);

        Assert.Equal(valid, result.IsValid);
        if (!valid)
        {
            Assert.Equal("Reason", Assert.Single(result.Errors).PropertyName);
        }
    }

    [Fact]
    public void TheReasonOfADiscardHasAtMostFiveHundredCharacters()
    {
        var validator = new DiscardInventoryEventStopValidator();

        Assert.True(validator.Validate(DiscardInventoryEventStopCommand.From(
            Tenant, Guid.CreateVersion7(), new DiscardInventoryEventStopRequest(new string('x', 500)))).IsValid);
        Assert.False(validator.Validate(DiscardInventoryEventStopCommand.From(
            Tenant, Guid.CreateVersion7(), new DiscardInventoryEventStopRequest(new string('x', 501)))).IsValid);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("Stopped", true)]
    [InlineData("Retried", true)]
    [InlineData("Discarded", true)]
    [InlineData("stopped", false)]
    [InlineData("Parked", false)]
    public void TheListFiltersByAnExactStatusName(string? status, bool valid)
    {
        var result = new ListInventoryEventStopsValidator().Validate(new ListInventoryEventStopsQuery(Tenant, status, 1, 50));

        Assert.Equal(valid, result.IsValid);
    }
}
