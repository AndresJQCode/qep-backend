using System.Globalization;
using Modules.Pos.Domain;

namespace Modules.Pos.UnitTests;

public sealed class PosTypesTests
{
    // PosSaleId es la clave de idempotencia y la manda el cliente: un Guid vacío no identifica
    // ningún intento.
    [Fact]
    public void ASaleIdCannotBeEmpty()
    {
        var error = Assert.Throws<PosDomainException>(() => new PosSaleId(Guid.Empty));

        Assert.Equal("pos.sale.id_required", error.Code);
    }

    [Theory]
    [InlineData("2", true)]
    [InlineData("2.00", true)]
    [InlineData("209.30", true)]
    [InlineData("2.005", false)]
    [InlineData("0.001", false)]
    public void HasValidScaleAcceptsAtMostTwoDecimals(string value, bool expected)
    {
        Assert.Equal(expected, PosLimits.HasValidScale(decimal.Parse(value, CultureInfo.InvariantCulture)));
    }
}
