using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class ReplaceProjectRolesValidatorTests
{
    private static readonly ReplaceProjectRolesValidator Validator = new();

    private static ProjectRoleRequest Row(
        string? name = "Desarrollador",
        decimal? rate = 120_000m,
        bool? archived = false,
        Guid? id = null,
        IReadOnlyList<RoleRateRequest?>? rates = null) =>
        new(id ?? Guid.CreateVersion7(), name, rate, archived, rates);

    private static RoleRateRequest Rate(string? currency = "USD", decimal? hourlyRate = 35m) => new(currency, hourlyRate);

    [Fact]
    public void AnEmptyNameMarksItsRowWithTheContractMessage()
    {
        var request = new ReplaceProjectRolesRequest([Row(), Row(name: "  ")]);

        var result = Validator.Validate(request);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Roles[1].Name", error.PropertyName);
        Assert.Equal("Escribe el nombre del rol.", error.ErrorMessage);
    }

    [Fact]
    public void AWellFormedListIsValid()
    {
        var request = new ReplaceProjectRolesRequest([Row(), Row(name: "Diseñador", rate: 90_000.5m, archived: true)]);

        Assert.True(Validator.Validate(request).IsValid);
    }

    public static TheoryData<string, ReplaceProjectRolesRequest, string> RowsOutOfShape => new()
    {
        { "name of 81", new([Row(name: new string('a', 81))]), "Roles[0].Name" },
        { "rate null", new([Row(rate: null)]), "Roles[0].HourlyRate" },
        { "rate negative", new([Row(rate: -1m)]), "Roles[0].HourlyRate" },
        { "rate with three decimals", new([Row(rate: 10.001m)]), "Roles[0].HourlyRate" },
        { "rate above the maximum", new([Row(rate: 1_000_000_000_000m)]), "Roles[0].HourlyRate" },
        { "archived null", new([Row(archived: null)]), "Roles[0].Archived" },
        { "empty id", new([Row(id: Guid.Empty)]), "Roles[0].Id" },
        { "roles null", new(null), "Roles" },
        { "rates empty", new([Row(rates: [])]), "Roles[0].Rates" },
        { "rate currency outside the catalog", new([Row(rates: [Rate("XXX")])]), "Roles[0].Rates[0].Currency" },
        { "rate currency null", new([Row(rates: [Rate(null)])]), "Roles[0].Rates[0].Currency" },
        { "rate currency empty", new([Row(rates: [Rate("")])]), "Roles[0].Rates[0].Currency" },
        { "rate currency repeated", new([Row(rates: [Rate("USD"), Rate("COP", 120_000m), Rate("USD", 40m)])]), "Roles[0].Rates[2].Currency" },
        { "rate currency repeated with another case", new([Row(rates: [Rate("USD"), Rate("usd")])]), "Roles[0].Rates[1].Currency" },
        { "rates rate null", new([Row(rates: [Rate(hourlyRate: null)])]), "Roles[0].Rates[0].HourlyRate" },
        { "rates rate negative", new([Row(rates: [Rate(hourlyRate: -1m)])]), "Roles[0].Rates[0].HourlyRate" },
        { "rates rate with three decimals", new([Row(rates: [Rate(hourlyRate: 10.001m)])]), "Roles[0].Rates[0].HourlyRate" },
        { "rates rate above the maximum", new([Row(rates: [Rate(hourlyRate: 1_000_000_000_000m)])]), "Roles[0].Rates[0].HourlyRate" },
        { "rates element null", new([Row(rates: [null])]), "Roles[0].Rates[0]" },
    };

    [Theory]
    [MemberData(nameof(RowsOutOfShape))]
    public void ARowOutOfShapeIsAValidationErrorOnThatRow(string scenario, ReplaceProjectRolesRequest request, string expectedPath)
    {
        var result = Validator.Validate(request);

        Assert.True(result.Errors.Count > 0, scenario);
        Assert.All(result.Errors, error => Assert.Equal(expectedPath, error.PropertyName));
    }

    [Fact]
    public void RatesTakeTheMessagesOfTheHourlyRate()
    {
        var request = new ReplaceProjectRolesRequest(
            [Row(rates: [Rate(hourlyRate: null)]), Row(name: "B", rates: [Rate(hourlyRate: -1m)]), Row(name: "C", rates: [Rate(hourlyRate: 1_000_000_000_000m)]), Row(name: "D", rates: [Rate(hourlyRate: 10.001m)])]);

        var errors = Validator.Validate(request).Errors;

        Assert.Equal(
            [
                ("Roles[0].Rates[0].HourlyRate", "Escribe la tarifa por hora."),
                ("Roles[1].Rates[0].HourlyRate", "La tarifa no puede ser negativa."),
                ("Roles[2].Rates[0].HourlyRate", "La tarifa es demasiado alta."),
                ("Roles[3].Rates[0].HourlyRate", "La tarifa admite hasta dos decimales."),
            ],
            errors.Select(error => (error.PropertyName, error.ErrorMessage)));
    }

    [Fact]
    public void WithRatesTheHourlyRateIsIgnoredAndWithoutThemItIsStillRequired()
    {
        var withRates = new ReplaceProjectRolesRequest([Row(rate: null, rates: [Rate("COP", 120_000m), Rate("USD", 35m)])]);
        var without = new ReplaceProjectRolesRequest([Row(rate: null)]);

        Assert.True(Validator.Validate(withRates).IsValid);
        Assert.Equal(["Roles[0].HourlyRate"], Validator.Validate(without).Errors.Select(error => error.PropertyName));
    }

    [Fact]
    public void AListWithOneRatePerCurrencyIsValid()
    {
        var request = new ReplaceProjectRolesRequest([Row(rates: [Rate("COP", 120_000m), Rate("USD", 35m), Rate("EUR", 30.5m)])]);

        Assert.True(Validator.Validate(request).IsValid);
    }

    // El catálogo tiene tres monedas: con más tarifas que eso no hay nada que revisar fila por fila, así que sale un solo error y no uno por fila.
    [Theory]
    [InlineData(4)]
    [InlineData(5_000)]
    public void MoreRatesThanTheCatalogIsOneErrorOnRatesAndNoRowIsChecked(int count)
    {
        var request = new ReplaceProjectRolesRequest(
            [Row(rates: [.. Enumerable.Range(0, count).Select(_ => (RoleRateRequest?)Rate("XXX", -1m))])]);

        var error = Assert.Single(Validator.Validate(request).Errors);

        Assert.Equal(("Roles[0].Rates", "Puedes guardar hasta 3 tarifas por rol."), (error.PropertyName, error.ErrorMessage));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(5_000)]
    public void MoreRolesThanTheCapIsOneErrorOnRolesAndNoRowIsChecked(int count)
    {
        var request = new ReplaceProjectRolesRequest(
            [.. Enumerable.Range(0, count).Select(_ => (ProjectRoleRequest?)Row(name: " ", rate: null))]);

        var error = Assert.Single(Validator.Validate(request).Errors);

        Assert.Equal(("Roles", "Puedes guardar hasta 100 roles."), (error.PropertyName, error.ErrorMessage));
    }

    [Fact]
    public void ARoleListAtTheCapWithEveryCurrencyIsValid()
    {
        var request = new ReplaceProjectRolesRequest(
            [.. Enumerable.Range(0, 100).Select(index => (ProjectRoleRequest?)Row(name: $"Rol {index}", rates: [Rate("COP", 1m), Rate("USD"), Rate("EUR")]))]);

        Assert.True(Validator.Validate(request).IsValid);
    }
}
