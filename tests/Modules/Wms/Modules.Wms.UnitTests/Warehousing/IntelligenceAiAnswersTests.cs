using System.Text.Json;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.6: lo que contesta el modelo sólo se muestra si pasa los enums y los
/// rangos de la bodega (criterio 2 de la tarjeta).</summary>
public sealed class IntelligenceAiAnswersTests
{
    private static readonly IntelligenceBrief Brief = new(
        "{}",
        [
            new IntelligenceBriefFact("f1", "WindowDays", null, 10m, "days"),
            new IntelligenceBriefFact("f2", "AisleOccupiedPct", "A1", 75.5m, "%"),
        ],
        [new IntelligenceSourceDto("Layout", 4, null, null, null)]);

    private static string Recommendation(
        string objective = "\"LessTravel\"",
        string scope = "\"ClassAB\"",
        string maxMoves = "25",
        string rules = """{"comfortLevelsOnly":true,"sameAisleOnly":false}""",
        string explanation = """["Mueve la clase A."]""",
        string evidence = """["f2"]""") =>
        $$"""
        {"objective":{{objective}},"scope":{{scope}},"maxMoves":{{maxMoves}},"rules":{{rules}},"explanation":{{explanation}},"evidence":{{evidence}}}
        """;

    private static string Question(string suggestedAction, string answer = """["Va bien."]""") =>
        $$"""{"answer":{{answer}},"evidence":["f1"],"suggestedAction":{{suggestedAction}}}""";

    private const string Suggestion =
        """{"objective":"Balance","scope":"All","maxMoves":200,"rules":{"comfortLevelsOnly":false,"sameAisleOnly":true}}""";

    [Fact]
    public void AValidRecommendationParses()
    {
        var parsed = IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: """["  Uno.\u0007  ","Dos\ntres."]"""), Brief);

        Assert.NotNull(parsed);
        Assert.Equal(Guid.Empty, parsed.AiRequestId);
        Assert.Equal(new RelocationParamsDto("LessTravel", "ClassAB", 25), parsed.Params);
        Assert.Equal(new RelocationRulesDto(true, false), parsed.Rules);
        Assert.Equal(["Uno.", "Dos\ntres."], parsed.Explanation);
        Assert.Same(Brief.Sources, parsed.Sources);
    }

    [Theory]
    [InlineData("\"Speed\"")]
    [InlineData("\"lesstravel\"")]
    [InlineData("\"0\"")]
    [InlineData("0")]
    [InlineData("null")]
    public void AnUnknownObjectiveIsInvalid(string objective) =>
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(objective: objective), Brief));

    [Theory]
    [InlineData("\"ClassC\"")]
    [InlineData("\"all\"")]
    [InlineData("null")]
    public void AnUnknownScopeIsInvalid(string scope) =>
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(scope: scope), Brief));

    [Theory]
    [InlineData("0")]
    [InlineData("201")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("\"10\"")]
    public void MaxMovesOutsideOneToTwoHundredIsInvalid(string maxMoves) =>
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(maxMoves: maxMoves), Brief));

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"comfortLevelsOnly":true}""")]
    [InlineData("""{"comfortLevelsOnly":true,"sameAisleOnly":"false"}""")]
    public void MissingRulesIsInvalid(string rules) =>
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(rules: rules), Brief));

    [Fact]
    public void EvidenceNotInTheBriefIsDropped()
    {
        var parsed = IntelligenceAiAnswers.TryParseRecommendation(
            Recommendation(evidence: """["f99","f2",7,"f2","f1"]"""), Brief);

        Assert.NotNull(parsed);
        Assert.Equal(["AisleOccupiedPct", "WindowDays"], parsed.Evidence.Select(item => item.Fact));
    }

    [Fact]
    public void EvidenceIsCappedAtEight()
    {
        var brief = Brief with
        {
            Facts = [.. Enumerable.Range(1, 10).Select(n => new IntelligenceBriefFact($"f{n}", "Anomaly", $"s{n}", n, "count"))],
        };

        var parsed = IntelligenceAiAnswers.TryParseRecommendation(
            Recommendation(evidence: JsonSerializer.Serialize(brief.Facts.Select(fact => fact.Id))), brief);

        Assert.Equal(8, parsed!.Evidence.Count);
    }

    [Fact]
    public void TooManyOrTooLongParagraphsAreInvalid()
    {
        static string Paragraphs(int count, int length = 3) =>
            JsonSerializer.Serialize(Enumerable.Repeat(new string('a', length), count));

        Assert.NotNull(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: Paragraphs(5, 800)), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: Paragraphs(6)), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: Paragraphs(1, 801)), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: "[]"), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: """["ok","   "]"""), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(Recommendation(explanation: """["ok",1]"""), Brief));
        Assert.NotNull(IntelligenceAiAnswers.TryParseExplanation($$"""{"paragraphs":{{Paragraphs(5)}}}""", Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseExplanation($$"""{"paragraphs":{{Paragraphs(6)}}}""", Brief));
        Assert.NotNull(IntelligenceAiAnswers.TryParseQuestion(Question("null", Paragraphs(6)), Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseQuestion(Question("null", Paragraphs(7)), Brief));
    }

    [Theory]
    [InlineData("""{"objective":"Speed","scope":"All","maxMoves":10,"rules":{"comfortLevelsOnly":false,"sameAisleOnly":false}}""")]
    [InlineData("""{"objective":"Balance","scope":"All","maxMoves":999,"rules":{"comfortLevelsOnly":false,"sameAisleOnly":false}}""")]
    [InlineData("""{"objective":"Balance","scope":"All","maxMoves":10}""")]
    [InlineData("\"approve\"")]
    public void ASuggestedActionWithAnUnknownEnumMakesTheAnswerInvalid(string suggestedAction) =>
        Assert.Null(IntelligenceAiAnswers.TryParseQuestion(Question(suggestedAction), Brief));

    [Fact]
    public void ANullSuggestedActionIsFine()
    {
        var without = IntelligenceAiAnswers.TryParseQuestion(Question("null"), Brief);
        var with = IntelligenceAiAnswers.TryParseQuestion(Question(Suggestion), Brief);

        Assert.Null(without!.SuggestedAction);
        Assert.Equal(["Va bien."], without.Answer);
        Assert.Same(Brief.Sources, without.Sources);
        Assert.Equal(
            new RelocationSuggestionDto(new RelocationParamsDto("Balance", "All", 200), new RelocationRulesDto(false, true)),
            with!.SuggestedAction);
        // Es obligatoria en el esquema: ausente no es lo mismo que null.
        Assert.Null(IntelligenceAiAnswers.TryParseQuestion("""{"answer":["a"],"evidence":[]}""", Brief));
    }

    [Fact]
    public void EvidenceValuesComeFromTheBriefNotFromTheModel()
    {
        var parsed = IntelligenceAiAnswers.TryParseRecommendation(
            Recommendation(evidence: """["f2"]""").Replace("\"evidence\"", "\"value\":999,\"unit\":\"x\",\"evidence\""), Brief);

        Assert.Equal([new IntelligenceEvidenceDto("AisleOccupiedPct", "A1", 75.5m, "%")], parsed!.Evidence);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es json")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void AnythingElseIsInvalid(string json)
    {
        Assert.Null(IntelligenceAiAnswers.TryParseRecommendation(json, Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseExplanation(json, Brief));
        Assert.Null(IntelligenceAiAnswers.TryParseQuestion(json, Brief));
    }
}
