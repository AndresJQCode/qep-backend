using Modules.Identity.Domain;

namespace Modules.Identity.UnitTests;

/// <summary>
/// Spec 2026-12-02 (preferencias de tabla). Las reglas de la tabla y de las columnas viven en el dominio:
/// el backend valida la FORMA de los ids, no el catálogo de columnas del frontend.
/// </summary>
public sealed class UserTablePreferenceTests
{
    private const string TableInvalid = "identity.preference.table.invalid";
    private const string ColumnsInvalid = "identity.preference.columns.invalid";

    private static TableColumnDraft Column(string? id, bool? visible = true) => new(id, visible);

    private static IdentityDomainException ColumnsRejected(IReadOnlyList<TableColumnDraft?>? columns)
    {
        var exception = Assert.Throws<IdentityDomainException>(() => UserTablePreference.ValidateColumns(columns));
        Assert.Equal(ColumnsInvalid, exception.Code);
        return exception;
    }

    [Fact]
    public void OrdersIsTheOnlyTableAndItMatchesExactly()
    {
        Assert.Equal("orders", UserTablePreference.ParseTable("orders"));
    }

    [Theory]
    [InlineData("Orders")]
    [InlineData("ORDERS")]
    [InlineData(" orders")]
    [InlineData("orders ")]
    [InlineData("orders\n")]
    [InlineData("customers")]
    [InlineData("")]
    [InlineData(null)]
    public void AnyOtherTableIsRejectedWithTheTableCode(string? table)
    {
        var exception = Assert.Throws<IdentityDomainException>(() => UserTablePreference.ParseTable(table));

        Assert.Equal(TableInvalid, exception.Code);
    }

    [Fact]
    public void AValidListKeepsItsOrderAndItsHiddenColumns()
    {
        var columns = UserTablePreference.ValidateColumns(
            [Column("client"), Column("date", false), Column("Total_2-b", true)]);

        Assert.Equal(
            [new TableColumn("client", true), new TableColumn("date", false), new TableColumn("Total_2-b", true)],
            columns);
    }

    [Fact]
    public void IdsAreNotTrimmedNorLowercased()
    {
        var columns = UserTablePreference.ValidateColumns([Column("Client")]);

        Assert.Equal("Client", Assert.Single(columns).Id);
    }

    [Fact]
    public void AllColumnsHiddenIsValid()
    {
        var columns = UserTablePreference.ValidateColumns([Column("a", false), Column("b", false)]);

        Assert.All(columns, column => Assert.False(column.Visible));
    }

    [Fact]
    public void FiftyColumnsAreAccepted()
    {
        var drafts = Enumerable.Range(0, 50).Select(index => (TableColumnDraft?)Column($"c{index}")).ToArray();

        Assert.Equal(50, UserTablePreference.ValidateColumns(drafts).Count);
    }

    [Fact]
    public void FiftyOneColumnsAreRejected()
    {
        var drafts = Enumerable.Range(0, 51).Select(index => (TableColumnDraft?)Column($"c{index}")).ToArray();

        ColumnsRejected(drafts);
    }

    [Fact]
    public void ANullOrEmptyListIsRejected()
    {
        ColumnsRejected(null);
        ColumnsRejected([]);
    }

    [Fact]
    public void ANullElementIsRejected() => ColumnsRejected([Column("a"), null]);

    [Fact]
    public void ARepeatedIdIsRejectedComparingOrdinally()
    {
        ColumnsRejected([Column("a"), Column("a", false)]);

        // Otra caja es otro id: la comparación es ordinal.
        Assert.Equal(2, UserTablePreference.ValidateColumns([Column("a"), Column("A")]).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData(" lead")]
    [InlineData("trail ")]
    [InlineData("año")]
    [InlineData("tilde-é")]
    [InlineData("dot.dot")]
    [InlineData("newline\n")]
    [InlineData("\nnewline")]
    public void AMalformedIdIsRejected(string? id) => ColumnsRejected([Column(id)]);

    [Fact]
    public void AnIdOf32CharactersIsAcceptedAndOneOf33IsNot()
    {
        Assert.Single(UserTablePreference.ValidateColumns([Column(new string('a', 32))]));

        ColumnsRejected([Column(new string('a', 33))]);
    }

    [Fact]
    public void AMissingVisibleIsRejectedInsteadOfSavedAsHidden() => ColumnsRejected([Column("a", null)]);

    [Fact]
    public void TheColumnsRoundTripThroughTheirJson()
    {
        var columns = new[] { new TableColumn("client", true), new TableColumn("date", false) };

        var json = UserTablePreference.SerializeColumns(columns);

        Assert.Equal("""[{"id":"client","visible":true},{"id":"date","visible":false}]""", json);
        Assert.Equal(columns, UserTablePreference.DeserializeColumns(json));
    }
}
