using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class RoundDraftAnswerTests
{
    private static readonly Guid Burger = Guid.Parse("01990000-0000-7000-8000-0000000000a1");
    private static readonly Guid Stew = Guid.Parse("01990000-0000-7000-8000-0000000000a2");
    private static readonly Guid Lemonade = Guid.Parse("01990000-0000-7000-8000-0000000000b1");
    private static readonly Guid CoconutLemonade = Guid.Parse("01990000-0000-7000-8000-0000000000b2");

    private static readonly Dictionary<string, Guid> Refs = new(StringComparer.Ordinal)
    {
        ["p1"] = Burger,
        ["p2"] = Stew,
        ["p3"] = Lemonade,
        ["p4"] = CoconutLemonade,
    };

    private static readonly Dictionary<Guid, string> Sellable = new()
    {
        [Burger] = "Hamburguesa",
        [Stew] = "Ajiaco",
        [Lemonade] = "Limonada natural",
        [CoconutLemonade] = "Limonada de coco",
    };

    private static string Answer(string items = "", string questions = "", string unmatched = "") =>
        $$"""{"items":[{{items}}],"questions":[{{questions}}],"unmatched":[{{unmatched}}]}""";

    private static string Item(string reference, string quantity = "1", string note = "null", string text = "hamburguesa") =>
        $$"""{"text":"{{text}}","ref":"{{reference}}","quantity":{{quantity}},"note":{{note}}}""";

    private static string Question(string refs, string quantity = "2", string note = "null", string text = "limonadas") =>
        $$"""{"text":"{{text}}","refs":[{{refs}}],"quantity":{{quantity}},"note":{{note}}}""";

    private static RoundDraftDto? Draft(string json, IReadOnlyDictionary<Guid, string>? sellable = null) =>
        RoundDraftAnswer.TryRead(json, Refs) is { } proposal
            ? RoundDraftAnswer.TryResolve(proposal, sellable ?? Sellable)
            : null;

    private static RoundDraftDto Usable(string json, IReadOnlyDictionary<Guid, string>? sellable = null) =>
        Assert.IsType<RoundDraftDto>(Draft(json, sellable));

    [Fact]
    public void TheE5AnswerBecomesTheDraft()
    {
        var draft = Usable(
            """
            {"items":[
               {"text":"hamburguesa","ref":"p1","quantity":1,"note":null},
               {"text":"hamburguesa","ref":"p1","quantity":1,"note":"Sin cebolla"},
               {"text":"ajiaco","ref":"p2","quantity":1,"note":null}],
             "questions":[{"text":"limonadas","refs":["p3","p4"],"quantity":2,"note":null}],
             "unmatched":[]}
            """);

        Assert.Equal(
            [
                new RoundDraftItemDto(Burger, "Hamburguesa", 1m, null),
                new RoundDraftItemDto(Burger, "Hamburguesa", 1m, "Sin cebolla"),
                new RoundDraftItemDto(Stew, "Ajiaco", 1m, null),
            ],
            draft.Items);
        var question = Assert.Single(draft.Questions);
        Assert.Equal(("limonadas", 2m, (string?)null), (question.Text, question.Quantity, question.Note));
        Assert.Equal(
            [
                new RoundDraftOptionDto(Lemonade, "Limonada natural"),
                new RoundDraftOptionDto(CoconutLemonade, "Limonada de coco"),
            ],
            question.Options);
        Assert.Empty(draft.Unmatched);
    }

    [Fact]
    public void WhatIsNotOnTheMenuIsUnmatched()
    {
        var draft = Usable(Answer(unmatched: """{"text":"sancocho","quantity":1}"""));

        Assert.Equal([new RoundDraftUnmatchedDto("sancocho", 1m)], draft.Unmatched);
        Assert.Empty(draft.Items);
        Assert.Empty(draft.Questions);
    }

    [Theory]
    [InlineData("p99")]
    [InlineData("01990000-0000-7000-8000-0000000000a1")]
    public void AnUnknownRefBecomesUnmatched(string reference)
    {
        var draft = Usable(Answer(items: Item(reference, "2")));

        Assert.Empty(draft.Items);
        Assert.Equal([new RoundDraftUnmatchedDto("hamburguesa", 2m)], draft.Unmatched);
    }

    [Fact]
    public void AProductThatStoppedSellingBecomesUnmatched()
    {
        var draft = Usable(Answer(items: Item("p1")), new Dictionary<Guid, string> { [Stew] = "Ajiaco" });

        Assert.Empty(draft.Items);
        Assert.Equal([new RoundDraftUnmatchedDto("hamburguesa", 1m)], draft.Unmatched);
    }

    [Fact]
    public void TheNameComesFromTheCatalog()
    {
        var draft = Usable(Answer(items: Item("p1", text: "hamburguesita")));

        Assert.Equal("Hamburguesa", Assert.Single(draft.Items).ProductName);
    }

    [Fact]
    public void AQuestionNeedsTwoOptions()
    {
        var one = Usable(Answer(questions: Question("\"p3\",\"p99\"", note: "\"Sin hielo\"")));
        var repeated = Usable(Answer(questions: Question("\"p3\",\"p3\"")));
        var none = Usable(Answer(questions: Question("\"p99\"")));

        Assert.Equal([new RoundDraftItemDto(Lemonade, "Limonada natural", 2m, "Sin hielo")], one.Items);
        Assert.Empty(one.Questions);
        Assert.Equal([new RoundDraftItemDto(Lemonade, "Limonada natural", 2m, null)], repeated.Items);
        Assert.Empty(repeated.Questions);
        Assert.Empty(none.Items);
        Assert.Empty(none.Questions);
        Assert.Equal([new RoundDraftUnmatchedDto("limonadas", 2m)], none.Unmatched);
    }

    [Fact]
    public void AQuestionOffersAtMostEightOptions()
    {
        var refs = Enumerable.Range(1, 12).ToDictionary(number => $"p{number}", _ => Guid.CreateVersion7());
        var sellable = refs.ToDictionary(entry => entry.Value, entry => entry.Key);
        var options = string.Join(',', refs.Keys.Select(key => $"\"{key}\""));
        var proposal = RoundDraftAnswer.TryRead(Answer(questions: Question(options)), refs);

        var draft = RoundDraftAnswer.TryResolve(proposal!, sellable);

        Assert.Equal(
            ["p1", "p2", "p3", "p4", "p5", "p6", "p7", "p8"],
            Assert.Single(draft!.Questions).Options.Select(option => option.ProductName));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("100000")]
    [InlineData("1.234")]
    [InlineData("\"2\"")]
    public void QuantitiesOutOfRangeAreNotUsable(string quantity) =>
        Assert.Null(Draft(Answer(items: Item("p1", quantity))));

    [Fact]
    public void ZeroIsLeftOutAndTheLimitsPass()
    {
        var draft = Usable(Answer(
            items: $"{Item("p1", "0")},{Item("p2", "0.5")},{Item("p3", "99999")}",
            questions: Question("\"p3\",\"p4\"", "0"),
            unmatched: """{"text":"sancocho","quantity":0}"""));

        Assert.Equal(
            [
                new RoundDraftItemDto(Stew, "Ajiaco", 0.5m, null),
                new RoundDraftItemDto(Lemonade, "Limonada natural", 99999m, null),
            ],
            draft.Items);
        Assert.Empty(draft.Questions);
        Assert.Empty(draft.Unmatched);
    }

    [Fact]
    public void ALongNoteIsCutInSight()
    {
        var longNote = new string('a', 250);
        var draft = Usable(Answer(
            items: string.Join(
                ',',
                Item("p1", note: $"\"{longNote}\""),
                Item("p2", note: "\"   \""),
                Item("p3", note: "\"  Sin\\n  hielo \"")),
            unmatched: $$"""{"text":"{{longNote}}","quantity":1}"""));

        Assert.Equal(new string('a', 199) + "…", draft.Items[0].Note);
        Assert.Null(draft.Items[1].Note);
        Assert.Equal("Sin hielo", draft.Items[2].Note);
        Assert.Equal(new string('a', 199) + "…", Assert.Single(draft.Unmatched).Text);
    }

    [Fact]
    public void TheSameProductAndNoteAreAddedUp()
    {
        var draft = Usable(Answer(items: string.Join(
            ',',
            Item("p1", "1"),
            Item("p1", "2"),
            Item("p1", "1", "\"sin cebolla\""),
            Item("p1", "1", "\"Sin cebolla\""),
            Item("p1", "1", "\"Poca sal\""))));

        Assert.Equal(
            [
                new RoundDraftItemDto(Burger, "Hamburguesa", 3m, null),
                new RoundDraftItemDto(Burger, "Hamburguesa", 2m, "sin cebolla"),
                new RoundDraftItemDto(Burger, "Hamburguesa", 1m, "Poca sal"),
            ],
            draft.Items);
        Assert.Null(Draft(Answer(items: $"{Item("p1", "99999")},{Item("p1", "1")}")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("no es json")]
    [InlineData("""{"items":[],"questions":[]}""")]
    [InlineData("""{"items":[1],"questions":[],"unmatched":[]}""")]
    [InlineData("""{"items":[{"text":"x","ref":"p1","quantity":1,"note":5}],"questions":[],"unmatched":[]}""")]
    [InlineData("""{"items":[{"text":"x","ref":"p1","quantity":1}],"questions":[],"unmatched":[]}""")]
    [InlineData("""{"items":[],"questions":[{"text":"x","refs":[1],"quantity":1,"note":null}],"unmatched":[]}""")]
    [InlineData("""{"items":[],"questions":[{"text":" ","refs":["p3","p4"],"quantity":1,"note":null}],"unmatched":[]}""")]
    [InlineData("""{"items":[],"questions":[],"unmatched":[{"text":"  ","quantity":1}]}""")]
    [InlineData("""{"items":[{"text":" ","ref":"p99","quantity":1,"note":null}],"questions":[],"unmatched":[]}""")]
    public void ABrokenAnswerIsNotUsable(string json) => Assert.Null(Draft(json));

    [Fact]
    public void MoreThanTwoHundredElementsAreNotUsable()
    {
        var unmatched = string.Join(',', Enumerable.Repeat("""{"text":"sancocho","quantity":1}""", 200));

        Assert.NotNull(Draft(Answer(unmatched: unmatched)));
        Assert.Null(Draft(Answer(items: Item("p1"), unmatched: unmatched)));
    }

    [Fact]
    public void AnEmptyAnswerIsAnEmptyDraft()
    {
        var draft = Usable(Answer());

        Assert.Empty(draft.Items);
        Assert.Empty(draft.Questions);
        Assert.Empty(draft.Unmatched);
    }
}
