using BuildingBlocks.Application;

namespace Modules.Customers.UnitTests;

/// <summary>
/// El <c>resourceId</c> de un evento de auditoría termina en <c>audit.entries.resource_id</c>, varchar(150): un productor que lo arma con
/// texto del usuario (el nombre de un archivo) lo pasa por <see cref="AuditResourceIds.Fit"/>. <c>BuildingBlocks.Application</c> no tiene
/// proyecto de pruebas propio; estas viven acá, en uno de los módulos que lo usa.
/// </summary>
public sealed class AuditResourceIdsTests
{
    [Fact]
    public void AShortValueIsKept() =>
        Assert.Equal("productos.xlsx", AuditResourceIds.Fit("productos.xlsx"));

    [Fact]
    public void ALongHeadIsCutAndTheTailIsKept()
    {
        var fitted = AuditResourceIds.Fit(new string('a', 200), " (n=1)");

        Assert.Equal(150, fitted.Length);
        Assert.EndsWith(" (n=1)", fitted, StringComparison.Ordinal);
    }

    // Cortar en medio de «😀» dejaría un sustituto alto suelto, que Postgres no admite como UTF-8 válido.
    [Fact]
    public void ASurrogatePairIsNeverSplit()
    {
        var fitted = AuditResourceIds.Fit(new string('a', 149) + "😀");

        Assert.Equal(149, fitted.Length);
        Assert.False(char.IsHighSurrogate(fitted[^1]));
    }

    [Fact]
    public void ATailThatDoesNotFitByItselfIsCutToo() =>
        Assert.Equal(150, AuditResourceIds.Fit("archivo.xlsx", new string('b', 400)).Length);
}
