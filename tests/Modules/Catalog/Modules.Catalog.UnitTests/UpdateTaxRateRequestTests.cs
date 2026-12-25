using System.Globalization;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using FluentValidation;
using Modules.Catalog.Application;

namespace Modules.Catalog.UnitTests;

public sealed class UpdateTaxRateRequestTests
{
    // The resolver is explicit: JsonSchemaExporter refuses options without one, and the serializer only fills it on first use, so the
    // schema test passed or failed depending on whether a Deserialize test ran before it.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    // /openapi/v1.json arma el esquema de cada cuerpo con JsonSchemaExporter. Un parámetro `JsonElement X = default` en el
    // constructor del record le daba un valor por defecto que no puede escribir, y el documento entero respondía 500.
    [Fact]
    public void ItsJsonSchemaCanBeExported()
    {
        var schema = Web.GetJsonSchemaAsNode(typeof(UpdateTaxRateRequest));

        Assert.NotNull(schema["properties"]?["minimumBase"]);
    }

    // Lo que el JsonElement existe para distinguir (spec impuestos por tipo §9.2): ausente conserva la base, null la quita.
    [Theory]
    [InlineData("""{"name":"ReteICA","percentage":0.966}""", JsonValueKind.Undefined)]
    [InlineData("""{"name":"ReteICA","percentage":0.966,"minimumBase":null}""", JsonValueKind.Null)]
    [InlineData("""{"name":"ReteICA","percentage":0.966,"minimumBase":4}""", JsonValueKind.Number)]
    public void AbsentNullAndNumberStayDistinct(string body, JsonValueKind expected)
    {
        var request = JsonSerializer.Deserialize<UpdateTaxRateRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(expected, request.MinimumBase.ValueKind);
    }

    // Lo que el comando recibe en cada caso.
    [Theory]
    [InlineData("""{"name":"ReteICA","percentage":0.966}""", true, null)]
    [InlineData("""{"name":"ReteICA","percentage":0.966,"minimumBase":null}""", false, null)]
    [InlineData("""{"name":"ReteICA","percentage":0.966,"minimumBase":4}""", false, "4")]
    [InlineData("""{"name":"ReteICA","percentage":0.966,"minimumBase":2.5}""", false, "2.5")]
    public void TheCommandKeepsClearsOrReplacesTheMinimumBase(string body, bool keeps, string? minimumBase)
    {
        var request = JsonSerializer.Deserialize<UpdateTaxRateRequest>(body, Web)!;

        var command = request.ToCommand(Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.Equal(keeps, command.KeepMinimumBase);
        Assert.Equal(minimumBase is null ? null : decimal.Parse(minimumBase, CultureInfo.InvariantCulture), command.MinimumBase);
    }

    // Texto (también con un escape Unicode roto), booleano y un número que no cabe en decimal.
    [Theory]
    [InlineData("\"4\"")]
    [InlineData("\"\\ud800\"")]
    [InlineData("true")]
    [InlineData("1e40")]
    public void AMinimumBaseThatIsNotANumberFailsOnItsField(string value)
    {
        var request = JsonSerializer.Deserialize<UpdateTaxRateRequest>(
            $$"""{"name":"ReteICA","percentage":0.966,"minimumBase":{{value}}}""", Web)!;

        var exception = Assert.Throws<ValidationException>(() => request.ToCommand(Guid.CreateVersion7(), Guid.CreateVersion7()));

        var error = Assert.Single(exception.Errors);
        Assert.Equal("MinimumBase", error.PropertyName);
        Assert.Equal("'Minimum Base' must be a number or null.", error.ErrorMessage);
    }
}
