using System.Text.Json;
using BuildingBlocks.Application;

namespace Bootstrapper.UnitTests.Json;

/// <summary>
/// La lectura «ausente, <c>null</c> o valor» (spec 811 §2.3) vive en <c>BuildingBlocks.Application</c>, que no tiene proyecto de
/// pruebas propio: se prueba aquí, como <c>IfMatchPreconditionTests</c>.
/// </summary>
public sealed class JsonFieldChoiceTests
{
    private static readonly JsonFieldReader<int> Integer = static (JsonElement value, out int result) => value.TryGetInt32(out result);

    [Fact]
    public void AnAbsentFieldIsKept()
    {
        var read = JsonFieldChoice.TryRead(default, JsonValueKind.Number, Integer, out var choice);

        Assert.True(read);
        Assert.True(choice.Keeps);
        Assert.Null(choice.Value);
    }

    [Fact]
    public void NullIsAChoiceWithoutValue()
    {
        var read = JsonFieldChoice.TryRead(Json("null"), JsonValueKind.Number, Integer, out var choice);

        Assert.True(read);
        Assert.False(choice.Keeps);
        Assert.Null(choice.Value);
    }

    [Fact]
    public void AValueOfTheKindIsRead()
    {
        var read = JsonFieldChoice.TryRead(Json("15"), JsonValueKind.Number, Integer, out var choice);

        Assert.True(read);
        Assert.False(choice.Keeps);
        Assert.Equal(15, choice.Value);
    }

    [Theory]
    [InlineData("\"15\"")]
    [InlineData("15.5")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void AnythingElseIsNotRead(string json)
    {
        var read = JsonFieldChoice.TryRead(Json(json), JsonValueKind.Number, Integer, out var choice);

        Assert.False(read);
        Assert.Equal(default, choice);
    }

    // "\ud800" es media pareja UTF-16: el parser lo acepta y es GetString(), dentro de TryGetGuid, quien lanza.
    [Fact]
    public void ATextWithABrokenEscapeIsNotRead()
    {
        var read = JsonFieldChoice.TryRead(
            Json("\"\\ud800\""),
            JsonValueKind.String,
            static (JsonElement value, out Guid result) => value.TryGetGuid(out result),
            out var choice);

        Assert.False(read);
        Assert.Equal(default, choice);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
