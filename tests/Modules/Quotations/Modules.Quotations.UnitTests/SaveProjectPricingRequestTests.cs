using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

public sealed class SaveProjectPricingRequestTests
{
    // El resolver es explícito: JsonSchemaExporter se niega a trabajar sin uno, y el serializador sólo lo llena en el primer uso.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    private const string Body =
        """{"pricingMode":"PerPhase","billingMode":"Executed","pricesCurrency":"COP"}""";

    // /openapi/v1.json arma el esquema de cada cuerpo con JsonSchemaExporter: un JsonElement por defecto en el constructor del
    // record lo hacía responder 500 (precedente UpdateTaxRateRequest.MinimumBase).
    [Fact]
    public void ItsJsonSchemaCanBeExported()
    {
        var schema = Web.GetJsonSchemaAsNode(typeof(SaveProjectPricingRequest));

        Assert.NotNull(schema["properties"]?["cutDay"]);
        Assert.NotNull(schema["properties"]?["advanceRequired"]);
    }

    // Lo que el JsonElement existe para distinguir (tarjeta 637): ausente conserva el día, null es el último día del mes.
    [Theory]
    [InlineData("""{"pricingMode":"PerPhase"}""", JsonValueKind.Undefined)]
    [InlineData("""{"pricingMode":"PerPhase","cutDay":null}""", JsonValueKind.Null)]
    [InlineData("""{"pricingMode":"PerPhase","cutDay":15}""", JsonValueKind.Number)]
    public void AbsentNullAndNumberStayDistinct(string body, JsonValueKind expected)
    {
        var request = JsonSerializer.Deserialize<SaveProjectPricingRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(expected, request.CutDay.ValueKind);
    }

    [Theory]
    [InlineData("""{"billingMode":"Executed"}""", null)]
    [InlineData("""{"billingMode":"Executed","advanceRequired":null}""", null)]
    [InlineData("""{"billingMode":"Executed","advanceRequired":true}""", true)]
    [InlineData("""{"billingMode":"Executed","advanceRequired":false}""", false)]
    public void TheAdvanceIsAbsentOrABoolean(string body, bool? expected)
    {
        var request = JsonSerializer.Deserialize<SaveProjectPricingRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(expected, request.AdvanceRequired);
    }

    [Fact]
    public void ABodyWithoutTheTermsIsNotWrittenWithThem()
    {
        var request = JsonSerializer.Deserialize<SaveProjectPricingRequest>(Body, Web)!;

        var written = JsonSerializer.Serialize(request, Web);

        Assert.DoesNotContain("\"cutDay\"", written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"x":null}""", null)]
    [InlineData("""{"x":15}""", 15)]
    [InlineData("""{"x":1}""", 1)]
    public void TheCutDayIsReadAsKeepLastDayOrADay(string body, int? day)
    {
        var value = JsonDocument.Parse(body).RootElement.GetProperty("x");

        Assert.True(ProjectCutDayChoice.TryRead(value, out var choice));
        Assert.Equal((false, day), (choice.Keeps, choice.Day));
    }

    [Fact]
    public void AnAbsentCutDayIsKept()
    {
        Assert.True(ProjectCutDayChoice.TryRead(default, out var choice));
        Assert.Equal((true, (int?)null), (choice.Keeps, choice.Day));
    }

    [Theory]
    [InlineData("""{"x":"15"}""")]
    [InlineData("""{"x":1.5}""")]
    [InlineData("""{"x":true}""")]
    public void ACutDayThatIsNotAnIntegerIsNotRead(string body)
    {
        var value = JsonDocument.Parse(body).RootElement.GetProperty("x");

        Assert.False(ProjectCutDayChoice.TryRead(value, out _));
    }
}
