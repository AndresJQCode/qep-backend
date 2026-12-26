using System.Text.Json;
using Api;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ArchitectureTests;

/// <summary>
/// Los casos del transformador de <c>JsonFieldTypeAttribute</c> que hoy no tiene ningún DTO de la API (tarjeta 811), sobre un host
/// mínimo. Vive aquí porque es el proyecto unitario que ve el interior de Api.
/// </summary>
public sealed class JsonFieldTypeSchemaTransformerTests
{
    [Fact]
    public async Task AReferenceTypeIsPublishedAsNullable()
    {
        var schemas = await SchemasOfAsync(app => app.MapPost("/body", (TextBody body) => Results.Ok()));

        var text = schemas.GetProperty("TextBody").GetProperty("properties").GetProperty("text");
        Assert.Equal(["null", "string"], TypesOf(text));
    }

    [Fact]
    public async Task ABodyThatOnlyAppearsNestedIsDescribedToo()
    {
        var schemas = await SchemasOfAsync(app => app.MapPost("/body", (OuterBody body) => Results.Ok()));

        var fields = schemas.GetProperty("NestedBody").GetProperty("properties");
        var day = fields.GetProperty("day");
        Assert.Equal(["null", "string"], TypesOf(day));
        Assert.Equal("date", day.GetProperty("format").GetString());
        // Sin el atributo sigue como estaba.
        Assert.Equal("#/components/schemas/JsonElement", fields.GetProperty("free").GetProperty("$ref").GetString());
    }

    [Fact]
    public async Task ATypeDeclaredAsNullableIsAccepted()
    {
        var schemas = await SchemasOfAsync(app => app.MapPost("/body", (CountBody body) => Results.Ok()));

        var count = schemas.GetProperty("CountBody").GetProperty("properties").GetProperty("count");
        Assert.Equal(["integer", "null"], TypesOf(count));
    }

    private static IEnumerable<string> TypesOf(JsonElement schema) =>
        schema.GetProperty("type").EnumerateArray().Select(type => type.GetString()!).OrderBy(type => type, StringComparer.Ordinal);

    private static async Task<JsonElement> SchemasOfAsync(Action<WebApplication> mapBody)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddOpenApi(options => options.AddSchemaTransformer<JsonFieldTypeSchemaTransformer>());
        await using var app = builder.Build();
        mapBody(app);
        app.MapOpenApi();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        using var document = JsonDocument.Parse(
            await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken));

        return document.RootElement.GetProperty("components").GetProperty("schemas").Clone();
    }

    private sealed record TextBody
    {
        [JsonFieldType(typeof(string))]
        public JsonElement Text { get; init; }
    }

    private sealed record CountBody
    {
        [JsonFieldType(typeof(int?))]
        public JsonElement Count { get; init; }
    }

    private sealed record OuterBody(NestedBody Inner);

    private sealed record NestedBody
    {
        [JsonFieldType(typeof(DateOnly))]
        public JsonElement Day { get; init; }

        public JsonElement Free { get; init; }
    }
}
