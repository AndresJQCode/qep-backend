using BuildingBlocks.Application;

namespace Bootstrapper.UnitTests.Preconditions;

/// <summary>
/// La lectura común del <c>If-Match</c> (tarjeta 585) vive en <c>BuildingBlocks.Application</c>, que no tiene proyecto de pruebas
/// propio: se prueba aquí, como <c>InboxClaimsCurveTests</c>. Fija lo que cada módulo aceptaba antes de consolidar las copias: las
/// dos reglas del cero (<c>&gt; 0</c> y <c>&gt;= 0</c>), el ETag opaco de Tenancy y el 428 con el mensaje de quien llama.
/// </summary>
public sealed class IfMatchPreconditionTests
{
    private const string Message = "A valid If-Match header containing the loaded project version is required.";
    private const string EtagMessage = "A valid If-Match header containing the loaded section etag is required.";

    [Theory]
    [InlineData("7", IfMatchZero.Rejected)]
    [InlineData("\"7\"", IfMatchZero.Rejected)]
    [InlineData("W/\"7\"", IfMatchZero.Rejected)]
    [InlineData("w/\"7\"", IfMatchZero.Rejected)]
    [InlineData("  W/ \"7\"  ", IfMatchZero.Rejected)]
    [InlineData("+7", IfMatchZero.Rejected)]
    [InlineData("\"\"7\"\"", IfMatchZero.Rejected)]
    [InlineData("7", IfMatchZero.Accepted)]
    [InlineData("\"7\"", IfMatchZero.Accepted)]
    [InlineData("W/\"7\"", IfMatchZero.Accepted)]
    [InlineData("w/\"7\"", IfMatchZero.Accepted)]
    [InlineData("  W/ \"7\"  ", IfMatchZero.Accepted)]
    [InlineData("+7", IfMatchZero.Accepted)]
    [InlineData("\"\"7\"\"", IfMatchZero.Accepted)]
    public void AVersionIsReadFromEveryFormTheSpaSends(string header, IfMatchZero zero)
    {
        Assert.Equal(7, IfMatchPrecondition.RequireVersion(header, zero, Message));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("\"0\"")]
    [InlineData("W/\"0\"")]
    public void ZeroIsRequiredPreconditionWhenTheRuleRejectsIt(string header)
    {
        var exception = Assert.Throws<PreconditionRequiredException>(
            () => IfMatchPrecondition.RequireVersion(header, IfMatchZero.Rejected, Message));

        Assert.Equal("precondition.if_match_required", exception.Code);
        Assert.Equal(Message, exception.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("\"0\"")]
    [InlineData("W/\"0\"")]
    public void ZeroIsAVersionWhenTheRuleAcceptsIt(string header)
    {
        Assert.Equal(0, IfMatchPrecondition.RequireVersion(header, IfMatchZero.Accepted, Message));
    }

    [Theory]
    [InlineData(null, IfMatchZero.Rejected)]
    [InlineData("", IfMatchZero.Rejected)]
    [InlineData("   ", IfMatchZero.Rejected)]
    [InlineData("\"\"", IfMatchZero.Rejected)]
    [InlineData("W/", IfMatchZero.Rejected)]
    [InlineData("W/\"\"", IfMatchZero.Rejected)]
    [InlineData("abc", IfMatchZero.Rejected)]
    [InlineData("-1", IfMatchZero.Rejected)]
    [InlineData("1.5", IfMatchZero.Rejected)]
    [InlineData("7,8", IfMatchZero.Rejected)]
    [InlineData("99999999999999999999", IfMatchZero.Rejected)]
    [InlineData(null, IfMatchZero.Accepted)]
    [InlineData("", IfMatchZero.Accepted)]
    [InlineData("   ", IfMatchZero.Accepted)]
    [InlineData("\"\"", IfMatchZero.Accepted)]
    [InlineData("W/", IfMatchZero.Accepted)]
    [InlineData("W/\"\"", IfMatchZero.Accepted)]
    [InlineData("abc", IfMatchZero.Accepted)]
    [InlineData("-1", IfMatchZero.Accepted)]
    [InlineData("1.5", IfMatchZero.Accepted)]
    [InlineData("7,8", IfMatchZero.Accepted)]
    [InlineData("99999999999999999999", IfMatchZero.Accepted)]
    public void AnInvalidHeaderIs428WithTheCallersMessage(string? header, IfMatchZero zero)
    {
        var exception = Assert.Throws<PreconditionRequiredException>(
            () => IfMatchPrecondition.RequireVersion(header, zero, Message));
        Assert.Equal("precondition.if_match_required", exception.Code);
        Assert.Equal(Message, exception.Message);

        var other = Assert.Throws<PreconditionRequiredException>(
            () => IfMatchPrecondition.RequireVersion(header, zero, EtagMessage));
        Assert.Equal("precondition.if_match_required", other.Code);
        Assert.Equal(EtagMessage, other.Message);
    }

    [Theory]
    [InlineData("\"abc\"", "abc")]
    [InlineData("W/\"abc\"", "abc")]
    [InlineData("abc", "abc")]
    [InlineData("\"7\"", "7")]
    public void AnOpaqueETagLosesOnlyItsWeakPrefixAndQuotes(string header, string expected)
    {
        Assert.Equal(expected, IfMatchPrecondition.RequireOpaque(header, EtagMessage));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\"\"")]
    [InlineData("W/\"\"")]
    public void AnEmptyOpaqueETagIs428WithTheCallersMessage(string? header)
    {
        var exception = Assert.Throws<PreconditionRequiredException>(
            () => IfMatchPrecondition.RequireOpaque(header, EtagMessage));

        Assert.Equal("precondition.if_match_required", exception.Code);
        Assert.Equal(EtagMessage, exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingMessageIsAProgrammingError(string message)
    {
        Assert.Throws<ArgumentException>(() => IfMatchPrecondition.RequireVersion("7", IfMatchZero.Rejected, message));
        Assert.Throws<ArgumentException>(() => IfMatchPrecondition.RequireOpaque("abc", message));
    }
}
