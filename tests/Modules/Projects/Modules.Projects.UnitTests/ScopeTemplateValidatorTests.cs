using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ScopeTemplateValidatorTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly ScopeTemplateWriteValidator Validator = new();

    private static ScopeItemRequest Item(string? text = "Tienda", string? detail = null, params ScopeEstimateRequest[] estimates) =>
        new(text, detail, estimates);

    private static ScopePhaseRequest Phase(string? name = "Construcción", bool? optional = false, params ScopeItemRequest[] items) =>
        new(name, optional, items);

    private static ScopeTemplateWriteRequest Template(
        string? name = "Tienda en línea",
        ScopePhaseRequest?[]? phases = null,
        ScopeItemRequest?[]? items = null,
        string? assumptions = "",
        string? exclusions = "") =>
        new(name, new ScopeTemplateContentRequest(phases ?? [], items ?? [], assumptions, exclusions));

    public static TheoryData<string, ScopeTemplateWriteRequest, string> OutOfShape => new()
    {
        { "empty name", Template(name: " "), "Name" },
        { "name of 121", Template(name: new string('a', 121)), "Name" },
        { "31 phases", Template(phases: Enumerable.Range(0, 31).Select(_ => Phase()).ToArray()), "Content.Phases" },
        { "301 items in total", Template(items: Enumerable.Range(0, 301).Select(_ => Item()).ToArray()), "Content" },
        { "phase without name", Template(phases: [Phase(name: "")]), "Content.Phases[0].Name" },
        { "optional null", Template(phases: [Phase(optional: null)]), "Content.Phases[0].Optional" },
        { "item without text", Template(phases: [Phase(items: Item(text: ""))]), "Content.Phases[0].Items[0].Text" },
        { "loose item of 2001", Template(items: [Item(text: new string('a', 2001))]), "Content.Items[0].Text" },
        { "detail of 4001", Template(items: [Item(detail: new string('a', 4001))]), "Content.Items[0].Detail" },
        { "hours 0", Template(items: [Item(estimates: new ScopeEstimateRequest(Developer, 0m))]), "Content.Items[0].Estimates[0].Hours" },
        { "hours 10000.5", Template(items: [Item(estimates: new ScopeEstimateRequest(Developer, 10_000.5m))]), "Content.Items[0].Estimates[0].Hours" },
        { "hours with three decimals", Template(items: [Item(estimates: new ScopeEstimateRequest(Developer, 1.001m))]), "Content.Items[0].Estimates[0].Hours" },
        { "hours null", Template(items: [Item(estimates: new ScopeEstimateRequest(Developer, null))]), "Content.Items[0].Estimates[0].Hours" },
        { "empty role", Template(items: [Item(estimates: new ScopeEstimateRequest(Guid.Empty, 1m))]), "Content.Items[0].Estimates[0].RoleId" },
        {
            "role repeated in the item",
            Template(items: [Item(estimates: [new ScopeEstimateRequest(Developer, 1m), new ScopeEstimateRequest(Developer, 2m)])]),
            "Content.Items[0].Estimates[1].RoleId"
        },
        { "assumptions of 4001", Template(assumptions: new string('a', 4001)), "Content.Assumptions" },
        { "exclusions of 4001", Template(exclusions: new string('a', 4001)), "Content.Exclusions" },
        { "content null", new ScopeTemplateWriteRequest("Tienda", null), "Content" },
    };

    [Theory]
    [MemberData(nameof(OutOfShape))]
    public void AFieldOutOfShapeIsAValidationErrorOnItsPath(string scenario, ScopeTemplateWriteRequest request, string expectedPath)
    {
        var result = Validator.Validate(request);

        Assert.True(result.Errors.Count > 0, scenario);
        Assert.All(result.Errors, error => Assert.Equal(expectedPath, error.PropertyName));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public void ADurationOutOfRangeIsAValidationErrorOnItsPhase(int days)
    {
        var result = Validator.Validate(Template(phases: [Phase() with { DurationBusinessDays = days }]));

        Assert.Equal("Content.Phases[0].DurationBusinessDays", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(1000)]
    public void AnEmptyOrValidDurationIsAccepted(int? days) =>
        Assert.True(Validator.Validate(Template(phases: [Phase() with { DurationBusinessDays = days }])).IsValid);

    [Fact]
    public void TheDurationGoesToTheContentAndBack()
    {
        var content = ScopeTemplateMapping.ToContent(
            new ScopeTemplateContentRequest([Phase() with { DurationBusinessDays = 10 }], [], "", ""));

        var dto = ScopeTemplateMapping.ToDto(ScopeTemplate.Create(Tenant, "Tienda", content, DateTimeOffset.UnixEpoch));

        Assert.Equal(10, Assert.Single(content.Phases).DurationBusinessDays);
        Assert.Equal(10, Assert.Single(dto.Content.Phases).DurationBusinessDays);
    }

    [Fact]
    public void AWellFormedTemplateIsValid()
    {
        var request = Template(
            phases:
            [
                Phase("Descubrimiento", false, Item("Talleres", "Con el equipo", new ScopeEstimateRequest(Developer, 8m))),
                Phase("Construcción", true, Item("Tienda", null, new ScopeEstimateRequest(Developer, 40m), new ScopeEstimateRequest(Designer, 12.5m))),
            ],
            items: [Item("Soporte")],
            assumptions: "El cliente aporta el contenido.",
            exclusions: "No incluye hosting.");

        Assert.True(Validator.Validate(request).IsValid);
    }

    [Fact]
    public async Task AnUnknownRoleIsAValidationErrorOnItsEstimate()
    {
        var roles = new FakeProjectRoleRepository();
        roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollador", RoleRates.Of(("COP", 100m)), "COP", archived: false, position: 1, DateTimeOffset.UnixEpoch));
        roles.Stored.Add(ProjectRole.Create(Tenant, Designer, "Diseñador", RoleRates.Of(("COP", 90m)), "COP", archived: true, position: 2, DateTimeOffset.UnixEpoch));
        var unknown = Guid.CreateVersion7();
        var content = new ScopeTemplateContentRequest(
            [Phase("Construcción", false, Item("Uno", null, new ScopeEstimateRequest(Developer, 1m)), Item("Dos", null, new ScopeEstimateRequest(unknown, 2m)))],
            [],
            "",
            "");

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            new ScopeTemplateRoles(roles).EnsureKnownAsync(Tenant, content, CancellationToken.None));

        var failure = Assert.Single(error.Errors);
        Assert.Equal("Content.Phases[0].Items[1].Estimates[0].RoleId", failure.PropertyName);
        Assert.Equal("Ese rol no existe en tu configuración.", failure.ErrorMessage);

        // Un rol archivado vale: los roles nunca se borran.
        var archivedOnly = new ScopeTemplateContentRequest([], [Item("Diseño", null, new ScopeEstimateRequest(Designer, 3m))], "", "");
        await new ScopeTemplateRoles(roles).EnsureKnownAsync(Tenant, archivedOnly, CancellationToken.None);
    }
}
