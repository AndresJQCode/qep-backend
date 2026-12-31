using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Lo que <c>/openapi/v1.json</c> publica de los campos de un cuerpo que distinguen ausente de <c>null</c> (tarjeta 811): en C# son
/// <c>JsonElement</c> y sin ayuda salen sin tipo, así que el frontend no sabe qué mandar.
/// </summary>
public sealed class OpenApiRequestFieldsTests
{
    private static readonly (string Schema, string Field, string Type, string Format, bool Required)[] Fields =
    [
        ("UpdateProjectStoryRequest", "startDate", "string", "date", false),
        ("SaveProjectPricingRequest", "cutDay", "integer", "int32", false),
        ("UpdateTaxRateRequest", "minimumBase", "number", "double", false),
        ("CreateQuotationRequest", "operationCityId", "string", "uuid", false),
        ("SaveQuotationRequest", "operationCityId", "string", "uuid", false),
        ("SaveOrderEditsRequest", "operationCityId", "string", "uuid", false),
        // Las vistas previas heredan el campo.
        ("PreviewNewQuotationRequest", "operationCityId", "string", "uuid", false),
        ("PreviewQuotationRequest", "operationCityId", "string", "uuid", false),
        ("PreviewOrderEditsRequest", "operationCityId", "string", "uuid", false),
        // La ausencia es un 422: va obligatorio aunque acepte null.
        ("SaveIpcRateRequest", "expectedRate", "number", "double", true),
        ("MembershipProfileUpdateRequest", "phone", "string", "-", false),
        ("PositionRequest", "reportsToId", "string", "uuid", false),
        ("PositionRequest", "examFrequencyMonths", "integer", "int32", false),
    ];

    [Fact]
    public async Task FieldsThatTellAbsentFromNullPublishTheirType()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        // Se comparan todos juntos para que una falla muestre lo publicado de cada campo y no sólo del primero.
        var expected = Fields.Select(field =>
            $"{field.Schema}.{field.Field}: type=null,{field.Type} format={field.Format}{(field.Required ? " required" : string.Empty)}");
        var published = Fields.Select(field =>
            $"{field.Schema}.{field.Field}: {Describe(schemas.GetProperty(field.Schema), field.Field)}");
        var (wanted, actual) = (string.Join('\n', expected), string.Join('\n', published));
        // Assert.True y no Assert.Equal: Equal recorta las cadenas alrededor de la primera diferencia.
        Assert.True(wanted == actual, $"Esperado:\n{wanted}\nPublicado:\n{actual}");
    }

    // Un esquema sin «type» se describe con su JSON tal cual: es lo que hay que ver cuando sale como referencia.
    private static string Describe(JsonElement body, string field)
    {
        var schema = body.GetProperty("properties").GetProperty(field);
        if (!schema.TryGetProperty("type", out var type))
        {
            return schema.GetRawText();
        }

        var types = type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Select(item => item.GetString()!)
            : [type.GetString()!];
        var format = schema.TryGetProperty("format", out var value) ? value.GetString() : "-";
        var pattern = schema.TryGetProperty("pattern", out _) ? " pattern" : string.Empty;
        var required = body.TryGetProperty("required", out var names)
            && names.EnumerateArray().Any(name => name.GetString() == field) ? " required" : string.Empty;
        // «null» primero y el resto en orden: el orden en que el exportador lista los tipos no es parte del contrato.
        return $"type={string.Join(',', types.OrderBy(name => name != "null").ThenBy(name => name, StringComparer.Ordinal))} format={format}{pattern}{required}";
    }
}
