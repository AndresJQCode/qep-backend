using FluentValidation.Results;
using Modules.Catalog.Application;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// Las reglas de una fila del Excel de productos que la fila sola decide (tarjeta 549): un código por regla y el nombre del campo de la
/// fila que el frontend marca (<c>Code</c>, <c>Prices.COP</c>, <c>Discounts.1-9</c>…).
/// </summary>
public sealed class ExcelProductRowRulesTests
{
    private static readonly ProductDiscountRange OneToNine = new(1, 9);

    private static ExcelProductRow Row(
        string? code = "VEL-001",
        string? barcode = null,
        string? name = "Vela de soja",
        string? description = null,
        string? status = "Activo",
        string? tracksInventory = "Sí",
        string? copPrice = "45000",
        string? discount = null) =>
        new(
            2,
            code,
            barcode,
            name,
            Variant: null,
            description,
            status,
            TaxRate: null,
            tracksInventory,
            new Dictionary<string, string?> { ["COP"] = copPrice },
            new Dictionary<ProductDiscountRange, string?> { [OneToNine] = discount });

    private static List<ValidationFailure> Validate(ExcelProductRow row) => new ExcelProductRowRules().Validate(row).Errors;

    private static void AssertSingle(ExcelProductRow row, string code, string field)
    {
        var failure = Assert.Single(Validate(row));
        Assert.Equal(code, failure.ErrorCode);
        Assert.Equal(field, failure.PropertyName);
        Assert.False(string.IsNullOrWhiteSpace(failure.ErrorMessage));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void ACodeIsRequired(string? code) =>
        AssertSingle(Row(code: code), "catalog.import.row.code_required", "Code");

    [Fact]
    public void ACodeCannotPassTheVariantLimit() =>
        AssertSingle(Row(code: new string('A', 61)), "catalog.import.row.code_too_long", "Code");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ANameIsRequired(string? name) =>
        AssertSingle(Row(name: name), "catalog.import.row.name_required", "Name");

    [Fact]
    public void ANameCannotPassTheProductLimit() =>
        AssertSingle(Row(name: new string('N', 201)), "catalog.import.row.name_too_long", "Name");

    [Fact]
    public void ADescriptionCannotPassTheLimit() =>
        AssertSingle(Row(description: new string('D', 2001)), "catalog.import.row.description_too_long", "Description");

    [Fact]
    public void ABarcodeCannotPassTheLimit() =>
        AssertSingle(Row(barcode: new string('7', 65)), "catalog.import.row.barcode_too_long", "Barcode");

    [Fact]
    public void AStatusMustBeActiveOrInactive() =>
        AssertSingle(Row(status: "Pendiente"), "catalog.import.row.status_invalid", "Status");

    [Fact]
    public void TrackingInventoryMustBeYesOrNo() =>
        AssertSingle(Row(tracksInventory: "Tal vez"), "catalog.import.row.inventory_invalid", "TracksInventory");

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("10.123")]
    [InlineData("45.000")]
    [InlineData("1e3")]
    [InlineData("10000000000000000")]
    public void APriceMustBeANonNegativeNumberWithAtMostTwoDecimalsThatFitsTheColumn(string price) =>
        AssertSingle(Row(copPrice: price), "catalog.import.row.price_invalid", "Prices.COP");

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("100.5")]
    [InlineData("10.555")]
    public void ADiscountMustBeANumberBetweenZeroAndOneHundredWithAtMostTwoDecimals(string discount) =>
        AssertSingle(Row(discount: discount), "catalog.import.row.discount_invalid", "Discounts.1-9");

    [Fact]
    public void EveryBrokenRuleIsReportedOnItsOwnField()
    {
        var failures = Validate(Row(code: null, name: null, status: "x", copPrice: "-1", discount: "500"));

        Assert.Equal(
            [
                ("Code", "catalog.import.row.code_required"),
                ("Discounts.1-9", "catalog.import.row.discount_invalid"),
                ("Name", "catalog.import.row.name_required"),
                ("Prices.COP", "catalog.import.row.price_invalid"),
                ("Status", "catalog.import.row.status_invalid"),
            ],
            failures.Select(failure => (failure.PropertyName, failure.ErrorCode)).Order().ToArray());
    }

    [Fact]
    public void AcceptsTheValuesTheExportWrites()
    {
        // Lo que escribe ClosedXmlProductExportBuilder: los dos estados, Sí y No, y las celdas vacías de lo que la variante no tiene.
        Assert.Empty(Validate(Row(status: "Activo", tracksInventory: "Sí", copPrice: "45000", discount: "10")));
        Assert.Empty(Validate(Row(status: "Inactivo", tracksInventory: "No", copPrice: "12.5", discount: "7.5")));
        Assert.Empty(Validate(Row(status: null, tracksInventory: null, copPrice: null, discount: null)));
        Assert.Empty(Validate(Row(status: "activo", tracksInventory: "si", copPrice: "0", discount: "100")));
        Assert.Empty(Validate(Row(discount: "0", barcode: new string('7', 64), description: new string('D', 2000))));
    }
}
