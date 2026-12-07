using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.4: los esquemas del modo estricto y las instrucciones fijas.</summary>
public sealed class IntelligenceAiSchemasTests
{
    private static readonly string[] Allowed = ["type", "properties", "required", "additionalProperties", "enum", "items", "description"];

    [Fact]
    public void EverySchemaIsStrictShaped()
    {
        Assert.All(
            [IntelligenceAiSchemas.Recommendation, IntelligenceAiSchemas.Explanation, IntelligenceAiSchemas.Question],
            schema =>
            {
                using var document = JsonDocument.Parse(schema);
                Assert.Equal("object", document.RootElement.GetProperty("type").GetString());
                AssertStrict(document.RootElement);
            });
    }

    [Fact]
    public void TheSchemasAskForWhatTheParsersRead()
    {
        using var recommendation = JsonDocument.Parse(IntelligenceAiSchemas.Recommendation);
        using var explanation = JsonDocument.Parse(IntelligenceAiSchemas.Explanation);
        using var question = JsonDocument.Parse(IntelligenceAiSchemas.Question);

        Assert.Equal(
            ["objective", "scope", "maxMoves", "rules", "explanation", "evidence"], Required(recommendation.RootElement));
        Assert.Equal(["paragraphs"], Required(explanation.RootElement));
        Assert.Equal(["answer", "evidence", "suggestedAction"], Required(question.RootElement));
        var suggestion = question.RootElement.GetProperty("properties").GetProperty("suggestedAction");
        Assert.Equal(["object", "null"], suggestion.GetProperty("type").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["objective", "scope", "maxMoves", "rules"], Required(suggestion));
        foreach (var properties in new[] { recommendation.RootElement.GetProperty("properties"), suggestion.GetProperty("properties") })
        {
            Assert.Equal(Enum.GetNames<RelocationObjective>(), Enums(properties.GetProperty("objective")));
            Assert.Equal(Enum.GetNames<RelocationScope>(), Enums(properties.GetProperty("scope")));
            Assert.Equal(["comfortLevelsOnly", "sameAisleOnly"], Required(properties.GetProperty("rules")));
        }
    }

    [Fact]
    public void ThePurposesAreTheOnesOfTheSpecAndEveryPromptForbidsActing()
    {
        Assert.Equal("wms.relocation.recommendation", IntelligenceAiPrompts.RecommendationPurpose);
        Assert.Equal("wms.relocation.explanation", IntelligenceAiPrompts.ExplanationPurpose);
        Assert.Equal("wms.intelligence.question", IntelligenceAiPrompts.QuestionPurpose);
        Assert.All(
            [IntelligenceAiPrompts.Recommendation, IntelligenceAiPrompts.Explanation, IntelligenceAiPrompts.Question],
            prompt =>
            {
                Assert.Contains("No ejecutas", prompt, StringComparison.Ordinal);
                Assert.Contains("No inventes cifras", prompt, StringComparison.Ordinal);
            });
        Assert.Contains("id", IntelligenceAiPrompts.Recommendation, StringComparison.Ordinal);
        Assert.Contains("suggestedAction en null", IntelligenceAiPrompts.Question, StringComparison.Ordinal);
    }

    private static IEnumerable<string?> Required(JsonElement schema) =>
        schema.GetProperty("required").EnumerateArray().Select(item => item.GetString());

    private static IEnumerable<string?> Enums(JsonElement schema) =>
        schema.GetProperty("enum").EnumerateArray().Select(item => item.GetString());

    // Cada nodo usa sólo las palabras que aceptan los dos proveedores (sin minimum, maxLength ni maxItems) y cada objeto es cerrado.
    private static void AssertStrict(JsonElement schema)
    {
        Assert.All(schema.EnumerateObject().Select(property => property.Name), name => Assert.Contains(name, Allowed));
        if (schema.TryGetProperty("properties", out var properties))
        {
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(properties.EnumerateObject().Select(property => property.Name), Required(schema));
            foreach (var property in properties.EnumerateObject())
            {
                AssertStrict(property.Value);
            }
        }

        if (schema.TryGetProperty("items", out var items))
        {
            AssertStrict(items);
        }
    }
}
