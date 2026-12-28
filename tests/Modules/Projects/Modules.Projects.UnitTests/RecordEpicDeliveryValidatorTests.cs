using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 802): el cuerpo de la entrega de una fase.</summary>
public sealed class RecordEpicDeliveryValidatorTests
{
    private static readonly DateOnly AcceptedOn = new(2026, 12, 22);

    private static List<string> KeysOf(RecordEpicDeliveryRequest request) =>
        new RecordEpicDeliveryValidator().Validate(request).Errors.Select(error => error.PropertyName).Distinct().ToList();

    private static string Text(int length) => new('a', length);

    [Fact]
    public void TheDateAndTheNameAreRequired() =>
        Assert.Equal(["AcceptedOn", "AcceptedByName"], KeysOf(new RecordEpicDeliveryRequest(null, null, null)));

    [Fact]
    public void ABlankNameIsMissing() =>
        Assert.Equal(["AcceptedByName"], KeysOf(new RecordEpicDeliveryRequest(AcceptedOn, "   ", null)));

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void TheNameHoldsUpTo200CharactersOnceTrimmed(int length, bool valid) =>
        Assert.Equal(
            valid ? [] : ["AcceptedByName"],
            KeysOf(new RecordEpicDeliveryRequest(AcceptedOn, $"  {Text(length)}  ", null)));

    [Theory]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public void TheNoteHoldsUpTo2000CharactersOnceTrimmed(int length, bool valid) =>
        Assert.Equal(
            valid ? [] : ["Note"],
            KeysOf(new RecordEpicDeliveryRequest(AcceptedOn, "Marta Ruiz", $"  {Text(length)}  ")));

    [Fact]
    public void TheNoteIsOptional() => Assert.Empty(KeysOf(new RecordEpicDeliveryRequest(AcceptedOn, "Marta Ruiz", null)));

    [Theory]
    [InlineData("Marta\0Ruiz", "Acta", "AcceptedByName")]
    [InlineData("Marta Ruiz", "Ac\0ta", "Note")]
    public void TheNullCharacterIsRejected(string name, string note, string key) =>
        Assert.Equal([key], KeysOf(new RecordEpicDeliveryRequest(AcceptedOn, name, note)));
}
