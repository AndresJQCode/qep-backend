using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>El cuerpo de <c>count</c>: el hash de idempotencia de los cuerpos ya encolados no cambia con <c>lotCode</c>, y sus reglas.
/// </summary>
public sealed class CountTaskLineRequestTests
{
    private static readonly CountTaskLineRequest Body = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"), null, 2.5m,
        new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), "zebra-01");

    private static string Hash(CountTaskLineRequest body) => RequestHasher.Hash("POST", "/wms/tasks/count", body);

    [Fact]
    public void ABodyWithoutLotCodeKeepsItsHash() =>
        Assert.Equal("634df2f33644a563736ac2512a30b07198dbdda8a8bfe66b8483243c774954e7", Hash(Body));

    [Fact]
    public void ABodyWithALotIdKeepsItsHash() =>
        Assert.Equal(
            "a0c184ccfaf32d2f246d68563f94fb34e971244e7aea34cac0e2d6166f98a1e2",
            Hash(Body with { LotId = Guid.Parse("33333333-3333-3333-3333-333333333333") }));

    [Fact]
    public void AnotherLotCodeIsAnotherOperation() =>
        Assert.NotEqual(Hash(Body with { LotCode = "L1" }), Hash(Body with { LotCode = "L2" }));

    private static ValidationResult Validate(CountTaskLineRequest body) =>
        new CountTaskLineValidator().Validate(CountTaskLineCommand.From(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), body));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ALotCodeIsOptional(string? code)
    {
        Assert.True(Validate(Body with { LotCode = code }).IsValid);
        Assert.True(Validate(Body with { LotCode = code, LotId = Guid.NewGuid() }).IsValid);
    }

    [Fact]
    public void ALotCodeHasAtMostSixtyFourCharactersAfterTrimming()
    {
        Assert.True(Validate(Body with { LotCode = $"  {new string('L', 64)}  " }).IsValid);
        Assert.Equal("LotCode", Assert.Single(Validate(Body with { LotCode = new string('L', 65) }).Errors).PropertyName);
    }

    [Fact]
    public void ALotCodeWithANullCharacterIsInvalid() =>
        Assert.Equal("LotCode", Assert.Single(Validate(Body with { LotCode = "L" + '\0' + "1" }).Errors).PropertyName);

    [Fact]
    public void TheLotIdAndItsCodeDoNotTravelTogether() =>
        Assert.Equal(
            "LotCode", Assert.Single(Validate(Body with { LotCode = "L1", LotId = Guid.NewGuid() }).Errors).PropertyName);
}
