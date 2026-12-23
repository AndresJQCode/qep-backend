using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El cuerpo de <c>PUT …/charges/{chargeId}/lines</c> (spec 2026-12-23, tarjeta 651): la lista completa de horas desmarcadas. Vacía vale
/// (vuelve a marcar todo); ausente, con un id vacío o con más de 5.000 es un 422 en <c>excludedEntryIds</c>.</summary>
public sealed class SetProjectChargeLinesValidatorTests
{
    private static string[] InvalidFields(IReadOnlyList<Guid>? ids) =>
        new SetProjectChargeLinesValidator().Validate(new SetProjectChargeLinesRequest(ids))
            .Errors.Select(error => error.PropertyName).Distinct().ToArray();

    private static List<Guid> Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];

    [Fact]
    public void AnEmptyListAndUpToFiveThousandIdsAreValid()
    {
        Assert.Empty(InvalidFields([]));
        Assert.Empty(InvalidFields(Ids(5_000)));
    }

    [Fact]
    public void AMissingListAnEmptyIdOrTooManyIdsAreInvalid()
    {
        Assert.Equal(["ExcludedEntryIds"], InvalidFields(null));
        Assert.Equal(["ExcludedEntryIds"], InvalidFields([Guid.CreateVersion7(), Guid.Empty]));
        Assert.Equal(["ExcludedEntryIds"], InvalidFields(Ids(5_001)));
    }
}
