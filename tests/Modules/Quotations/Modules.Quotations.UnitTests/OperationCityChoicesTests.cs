using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>El <c>operationCityId</c> de un cuerpo: ausente conserva, <c>null</c> es el de la empresa y un GUID es ese municipio.</summary>
public sealed class OperationCityChoicesTests
{
    [Fact]
    public void AbsentNullAndACityAreThreeAnswers()
    {
        var city = Guid.Parse("0193b6a2-0000-7000-8000-000000002105");

        Assert.Equal(OperationCityChoice.Keep, OperationCityChoices.From(default, "quotation"));
        Assert.Equal(OperationCityChoice.Company, OperationCityChoices.From(Json("null"), "quotation"));
        Assert.Equal(
            OperationCityChoice.Explicit(city),
            OperationCityChoices.From(Json("\"0193b6a2-0000-7000-8000-000000002105\""), "quotation"));
    }

    [Theory]
    [InlineData("quotation", "\"bogota\"")]
    [InlineData("quotation", "15")]
    [InlineData("quotation", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("quotation", "\"\\ud800\"")]
    [InlineData("order", "\"bogota\"")]
    [InlineData("order", "15")]
    [InlineData("order", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("order", "\"\\ud800\"")]
    public void AnythingElseIsTheInvalidCityOfItsDocument(string prefix, string json)
    {
        var error = Assert.Throws<QuotationsDomainException>(() => OperationCityChoices.From(Json(json), prefix));

        Assert.Equal($"{prefix}.billing.operation_city_invalid", error.Code);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
