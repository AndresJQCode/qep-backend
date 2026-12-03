using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 2026-12-03 (cronología agrupada): un guardado deja una fila por producto con el mismo tipo, miembro e
/// instante exacto. La lectura las une en una sola entrada; sin miembro, o con otro instante o tipo, no se unen.</summary>
public sealed class HistoryGroupingTests
{
    private const string Edited = "Edited";
    private const string Created = "Created";

    private static readonly Guid MemberA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid MemberB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Save = new(2026, 12, 3, 15, 4, 5, TimeSpan.Zero);

    private static readonly Guid Id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Id2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Id3 = Guid.Parse("00000000-0000-0000-0000-000000000003");

    private static HistoryGrouping.Row Row(Guid id, string type, DateTimeOffset at, Guid? member, string? details) =>
        new(id, type, at, member, details);

    [Fact]
    public void SameSaveBecomesOneEntryWithEveryDetail()
    {
        // Llegan en desorden; el texto sale ordinal y el id es el menor del grupo.
        var rows = new[]
        {
            Row(Id3, Edited, Save, MemberA, "Quitó Jabón."),
            Row(Id1, Edited, Save, MemberA, "Agregó Vela x2."),
            Row(Id2, Edited, Save, MemberA, "Agregó Aceite x1."),
        };

        var result = HistoryGrouping.Merge(rows, Edited);

        var entry = Assert.Single(result);
        Assert.Equal(Id1, entry.Id);
        Assert.Equal(Edited, entry.EventType);
        Assert.Equal(Save, entry.EventAt);
        Assert.Equal(MemberA, entry.MemberId);
        Assert.Equal("Agregó Aceite x1.\nAgregó Vela x2.\nQuitó Jabón.", entry.Details);
    }

    [Fact]
    public void InterleavedRowsStillGroupAndCreatedGoesLast()
    {
        // Edited, Created, Edited en el mismo instante: el grupo de Edited no se parte por la fila intercalada.
        var rows = new[]
        {
            Row(Id1, Edited, Save, MemberA, "Agregó Aceite x1."),
            Row(Id2, Created, Save, MemberA, "Creó la cotización."),
            Row(Id3, Edited, Save, MemberA, "Quitó Jabón."),
        };

        var result = HistoryGrouping.Merge(rows, Edited);

        Assert.Equal(2, result.Count);
        Assert.Equal(Edited, result[0].EventType);
        Assert.Equal("Agregó Aceite x1.\nQuitó Jabón.", result[0].Details);
        Assert.Equal(Created, result[1].EventType);
        Assert.Equal("Creó la cotización.", result[1].Details);
    }

    [Fact]
    public void AnotherInstantOrMemberStaysApart()
    {
        var rows = new[]
        {
            Row(Id1, Edited, Save, MemberA, "Uno."),
            Row(Id2, Edited, Save.AddTicks(1), MemberA, "Dos."),
            Row(Id3, Edited, Save, MemberB, "Tres."),
        };

        var result = HistoryGrouping.Merge(rows, Edited);

        Assert.Equal(3, result.Count);
        var expected = new[] { "Dos.", "Tres.", "Uno." };
        Assert.Equal(
            expected,
            result.Select(entry => entry.Details).OrderBy(details => details, StringComparer.Ordinal));
    }

    [Fact]
    public void RowsWithoutMemberStayApart()
    {
        // Una integración (Shopify, tienda) no tiene miembro y su hora viene del borrador: no se agrupa.
        var rows = new[]
        {
            Row(Id1, Edited, Save, null, "Uno."),
            Row(Id2, Edited, Save, null, "Dos."),
        };

        var result = HistoryGrouping.Merge(rows, Edited);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void OtherEventTypesStayApart()
    {
        var rows = new[]
        {
            Row(Id1, "PartiesChanged", Save, MemberA, "Cambió el cliente."),
            Row(Id2, "PartiesChanged", Save, MemberA, "Cambió la dirección."),
        };

        var result = HistoryGrouping.Merge(rows, Edited);

        Assert.Equal(2, result.Count);
        Assert.All(result, entry => Assert.Equal("PartiesChanged", entry.EventType));
    }

    [Fact]
    public void NullDetailsAreSkipped()
    {
        var rows = new[]
        {
            Row(Id1, Edited, Save, MemberA, null),
            Row(Id2, Edited, Save, MemberA, "Quitó Jabón."),
            Row(Id3, Edited, Save, MemberA, null),
        };

        var entry = Assert.Single(HistoryGrouping.Merge(rows, Edited));

        Assert.Equal("Quitó Jabón.", entry.Details);
    }

    [Fact]
    public void AGroupOfOnlyNullDetailsHasNullDetails()
    {
        var rows = new[]
        {
            Row(Id1, Edited, Save, MemberA, null),
            Row(Id2, Edited, Save, MemberA, null),
        };

        var entry = Assert.Single(HistoryGrouping.Merge(rows, Edited));

        Assert.Null(entry.Details);
    }

    [Fact]
    public void ASingleRowIsUnchanged()
    {
        var row = Row(Id1, Edited, Save, MemberA, "Agregó Aceite x1.");
        var rows = new[] { row };

        var entry = Assert.Single(HistoryGrouping.Merge(rows, Edited));

        Assert.Equal(row, entry);
    }

    [Fact]
    public void ALongGroupIsNotTrimmed()
    {
        // Treinta líneas pasan de 500 caracteres: el texto se une entero, sin recorte.
        var details = Enumerable.Range(1, 30)
            .Select(n => $"Agregó el producto número {n:00} con un nombre largo para superar el límite de quinientos caracteres.")
            .ToArray();
        var rows = details
            .Select((text, index) => Row(Guid.CreateVersion7(), Edited, Save, MemberA, text))
            .ToArray();

        var entry = Assert.Single(HistoryGrouping.Merge(rows, Edited));

        Assert.Equal(string.Join("\n", details.Order(StringComparer.Ordinal)), entry.Details);
        Assert.True(entry.Details!.Length > 500);
    }
}
