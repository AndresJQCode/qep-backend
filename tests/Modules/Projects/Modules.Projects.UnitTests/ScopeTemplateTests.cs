using System.Text.Json;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ScopeTemplateTests
{
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");

    private static ScopeItem Item(string text, string? detail = null, params ScopeEstimate[] estimates) =>
        new(text, detail, estimates);

    private static ScopeTemplateContent Sample() => new(
        [
            new ScopePhase("Descubrimiento", false, [Item("Talleres"), Item("Entrevistas", "Con el equipo", new ScopeEstimate(Developer, 8m))], 10),
            new ScopePhase("Construcción", true, [Item("Tienda", null, new ScopeEstimate(Developer, 40m), new ScopeEstimate(Designer, 12.5m)), Item("Pagos"), Item("Envíos")]),
        ],
        [Item("Soporte")],
        "El cliente aporta el contenido.",
        "No incluye hosting.");

    [Fact]
    public void CountsPhasesAndItemsIncludingLooseOnes()
    {
        var content = Sample();

        Assert.Equal(2, content.PhaseCount);
        Assert.Equal(6, content.ItemCount);
    }

    [Fact]
    public void TwoContentsWithTheSameListsAreEqual()
    {
        var first = Sample();
        var second = Sample();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, first with { Assumptions = "Otro" });
        Assert.NotEqual(
            first,
            first with { Items = [Item("Soporte", null, new ScopeEstimate(Developer, 1m))] });
        Assert.NotEqual(
            first,
            first with { Phases = [first.Phases[0] with { DurationBusinessDays = 11 }, first.Phases[1]] });
    }

    [Fact]
    public void ATemplateSavedBeforeTheDurationReadsWithoutIt()
    {
        var content = JsonSerializer.Deserialize<ScopeTemplateContent>(
            """{"phases":[{"name":"Fase","optional":false,"items":[]}],"items":[],"assumptions":"","exclusions":""}""",
            ScopeTemplateContent.JsonOptions);

        Assert.NotNull(content);
        var phase = Assert.Single(content.Phases);
        Assert.Equal(("Fase", (int?)null), (phase.Name, phase.DurationBusinessDays));
    }

    [Fact]
    public void ContentRoundTripsThroughJsonUnchanged()
    {
        var content = Sample();

        var json = JsonSerializer.Serialize(content, ScopeTemplateContent.JsonOptions);
        var back = JsonSerializer.Deserialize<ScopeTemplateContent>(json, ScopeTemplateContent.JsonOptions);

        Assert.Equal(content, back);
        // Los conteos se derivan: no se guardan.
        Assert.DoesNotContain("phaseCount", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ATemplateIsCreatedAndUpdatedWholeAndBumpsTheVersion()
    {
        var now = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        var template = ScopeTemplate.Create(Guid.CreateVersion7(), " Tienda en línea ", Sample(), now);
        var version = template.Version;

        template.Update("Tienda", new ScopeTemplateContent([], [], string.Empty, string.Empty), now.AddHours(1));

        Assert.Equal("Tienda", template.Name);
        Assert.Equal(0, template.Content.ItemCount);
        Assert.Equal(version + 1, template.Version);
    }
}
