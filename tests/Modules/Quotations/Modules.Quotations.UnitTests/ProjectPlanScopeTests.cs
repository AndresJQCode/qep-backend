using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El alcance de una cotización de proyecto con plan (spec 2026-12-15 §2): fases e ítems estimados en horas por rol.
/// La red del dominio: el 422 de campo lo da antes el validador de la aplicación, por eso aquí se lanza
/// <see cref="ArgumentException"/>.
/// </summary>
public sealed class ProjectPlanScopeTests
{
    private static readonly Guid Development = Guid.CreateVersion7();
    private static readonly Guid Design = Guid.CreateVersion7();

    private static ProjectPlanEstimate Hours(Guid roleId, decimal hours) => new(roleId, hours);

    private static ProjectPlanItem Item(string text = "Ítem", params ProjectPlanEstimate[] estimates) =>
        new(Guid.CreateVersion7(), text, null, estimates);

    private static ProjectPlanPhase Phase(string name, bool optional, params ProjectPlanItem[] items) =>
        new(Guid.CreateVersion7(), name, optional, items);

    private static ProjectPlanScope Scope(
        IReadOnlyList<ProjectPlanPhase>? phases = null, IReadOnlyList<ProjectPlanItem>? items = null) =>
        ProjectPlanScope.Create(phases ?? [], items ?? [], string.Empty, string.Empty);

    public static TheoryData<string> ForbiddenShapes =>
        new()
        {
            "phases31", "items301", "sharedId", "repeatedRole", "zeroHours", "tooManyHours", "threeDecimals",
            "zeroDays", "negativeDays", "tooManyDays"
        };

    private static ProjectPlanPhase Lasting(string name, int? days, bool optional = false) =>
        new(Guid.CreateVersion7(), name, optional, [], DurationBusinessDays: days);

    [Theory]
    [MemberData(nameof(ForbiddenShapes))]
    public void CreateRejectsWhatTheLimitsForbid(string shape)
    {
        var shared = Guid.CreateVersion7();
        Func<ProjectPlanScope> build = shape switch
        {
            "phases31" => () => Scope(Enumerable.Range(0, 31).Select(_ => Phase("Fase", false)).ToArray()),
            "items301" => () => Scope(
                [Phase("Fase", false, Enumerable.Range(0, 200).Select(_ => Item()).ToArray())],
                Enumerable.Range(0, 101).Select(_ => Item()).ToArray()),
            "sharedId" => () => Scope(
                [new ProjectPlanPhase(shared, "Fase", false, [])], [new ProjectPlanItem(shared, "Ítem", null, [])]),
            "repeatedRole" => () => Scope(
                items: [Item("Ítem", Hours(Development, 1m), Hours(Development, 2m))]),
            "zeroHours" => () => Scope(items: [Item("Ítem", Hours(Development, 0m))]),
            "tooManyHours" => () => Scope(items: [Item("Ítem", Hours(Development, 10000.01m))]),
            "threeDecimals" => () => Scope(items: [Item("Ítem", Hours(Development, 1.005m))]),
            "zeroDays" => () => Scope([Lasting("Fase", 0)]),
            "negativeDays" => () => Scope([Lasting("Fase", -1)]),
            "tooManyDays" => () => Scope([Lasting("Fase", 1001)]),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        Assert.Throws<ArgumentException>(build);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(null)]
    public void ThePhaseDurationTakesTheEdgesOrNothing(int? days) =>
        Assert.Equal(days, Assert.Single(Scope([Lasting("Fase", days)]).Phases).DurationBusinessDays);

    [Fact]
    public void TwoPhasesWithAnotherDurationAreDifferent()
    {
        var ten = Lasting("Fase", 10);

        Assert.NotEqual(ten, ten with { DurationBusinessDays = 11 });
        Assert.Equal(ten, ten with { DurationBusinessDays = 10 });
        Assert.Equal(ten.GetHashCode(), (ten with { DurationBusinessDays = 10 }).GetHashCode());
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void APlanSavedBeforeTheDurationReadsWithoutIt()
    {
        var phase = JsonSerializer.Deserialize<ProjectPlanPhase>(
            """{"id":"01900000-0000-7000-8000-000000000001","name":"Fase","optional":false,"items":[],"price":500}""",
            Web);

        Assert.NotNull(phase);
        Assert.Equal(("Fase", (decimal?)500m, (int?)null), (phase.Name, phase.Price, phase.DurationBusinessDays));
    }

    [Fact]
    public void TheTotalAddsTheIncludedPhases()
    {
        var mobile = Lasting("App móvil", 20, optional: true);
        var scope = Scope(
            [Lasting("Descubrimiento", 10), Lasting("Construcción", 30), Lasting("Pruebas", 15), Lasting("Salida a producción", 5), mobile]);

        Assert.Equal(60, scope.TotalBusinessDays(new HashSet<Guid>()));
        Assert.Equal(80, scope.TotalBusinessDays(new HashSet<Guid> { mobile.Id }));
    }

    [Fact]
    public void TheTotalIsNullWhenAnIncludedPhaseHasNoDuration()
    {
        var none = new HashSet<Guid>();
        var mobile = Lasting("App móvil", null, optional: true);

        Assert.Null(Scope([Lasting("Descubrimiento", 10), Lasting("Pruebas", null)]).TotalBusinessDays(none));

        var withoutMobile = Scope(
            [Lasting("Descubrimiento", 10), Lasting("Construcción", 30), Lasting("Pruebas", 15), Lasting("Salida a producción", 5), mobile]);
        Assert.Equal(60, withoutMobile.TotalBusinessDays(none));
        Assert.Null(withoutMobile.TotalBusinessDays(new HashSet<Guid> { mobile.Id }));

        Assert.Null(Scope().TotalBusinessDays(none));
        Assert.Null(Scope([Lasting("App móvil", 20, optional: true)]).TotalBusinessDays(none));
    }

    [Fact]
    public void CreateAcceptsEmptyTextsAndTheEdgeOfTheLimits()
    {
        // D-7: se guarda mientras se escribe, así que un nombre y un texto vacíos valen.
        var scope = Scope([Phase(string.Empty, false, Item(string.Empty))]);

        Assert.Equal(1, scope.ItemCount);

        var atTheLimit = Scope(
            Enumerable.Range(0, 30).Select(_ => Phase("Fase", false, Enumerable.Range(0, 10).Select(_ => Item()).ToArray()))
                .ToArray());
        Assert.Equal(300, atTheLimit.ItemCount);
        Assert.NotNull(Scope(items: [Item("Ítem", Hours(Development, 10000m), Hours(Design, 0.01m))]));
    }

    [Fact]
    public void CreateCopiesTheListsItIsGiven()
    {
        var items = new List<ProjectPlanItem> { Item() };
        var scope = Scope(items: items);

        items.Add(Item());

        Assert.Single(scope.Items);
    }

    [Fact]
    public void ProgressCountsPhasesItemsAndHoursIncludingOptionalPhases()
    {
        var scope = Scope(
            [
                Phase(
                    "A", false,
                    Item("Uno", Hours(Development, 10m), Hours(Design, 4m)),
                    Item("Dos", Hours(Development, 6m))),
                Phase("B", true, Item("Tres")),
            ],
            [Item("Suelto", Hours(Design, 2.5m))]);

        var progress = scope.Progress();

        Assert.Equal(2, progress.Phases);
        Assert.Equal(4, progress.Items);
        Assert.Equal(22.5m, progress.Hours);
        Assert.Equal(
            [(Development, 16m), (Design, 6.5m)],
            progress.HoursByRole.Select(role => (role.RoleId, role.Hours)));
        Assert.Equal(1, progress.ItemsWithoutEstimate);
    }

    [Fact]
    public void GapsListWhatIsMissingInPhaseOrder()
    {
        Assert.Equal(
            [new ProjectPlanGap(ProjectPlanGapCode.ScopeEmpty, null, 1)], ProjectPlanScope.Empty.Gaps());

        var first = new ProjectPlanPhase(
            Guid.CreateVersion7(), string.Empty, false, [Item(string.Empty), Item("Con texto"), Item("Otro")]);
        var second = Phase("Sin ítems", false);
        var scope = Scope([first, second], [Item("Suelto")]);

        Assert.Equal(
            [
                new ProjectPlanGap(ProjectPlanGapCode.PhaseNameMissing, first.Id, 1),
                new ProjectPlanGap(ProjectPlanGapCode.ItemTextMissing, first.Id, 1),
                new ProjectPlanGap(ProjectPlanGapCode.ItemWithoutEstimate, first.Id, 3),
                new ProjectPlanGap(ProjectPlanGapCode.PhaseWithoutItems, second.Id, 1),
                new ProjectPlanGap(ProjectPlanGapCode.ItemWithoutEstimate, null, 1),
            ],
            scope.Gaps());

        var complete = Scope([Phase("Fase", false, Item("Ítem", Hours(Development, 1m)))]);
        Assert.Empty(complete.Gaps());
    }

    [Fact]
    public void WithPricingOfKeepsPricesValuesAndServiceTypesById()
    {
        var serviceType = Guid.CreateVersion7();
        var phaseId = Guid.CreateVersion7();
        var movedId = Guid.CreateVersion7();
        var droppedId = Guid.CreateVersion7();
        var saved = ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    phaseId, "Fase", false,
                    [new ProjectPlanItem(movedId, "Movido", null, [], serviceType, 2_000_000m)], 5_000_000m)
            ],
            [new ProjectPlanItem(droppedId, "Quitado", null, [], null, 1_000_000m)],
            string.Empty,
            string.Empty);

        var newPhaseId = Guid.CreateVersion7();
        var newItemId = Guid.CreateVersion7();
        var incoming = ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(phaseId, "Renombrada", false, []),
                // Lo que traiga el cuerpo no cuenta: el precio sale siempre de lo guardado.
                new ProjectPlanPhase(
                    newPhaseId, "Nueva", false,
                    [new ProjectPlanItem(movedId, "Movido", null, [], Guid.CreateVersion7(), 1m)], 9m),
            ],
            [new ProjectPlanItem(newItemId, "Nuevo", null, [])],
            "Supuestos",
            "Exclusiones");

        var result = incoming.WithPricingOf(saved);

        Assert.Equal(5_000_000m, result.Phases[0].Price);
        Assert.Null(result.Phases[1].Price);
        var moved = result.Phases[1].Items.Single();
        Assert.Equal(serviceType, moved.ServiceTypeId);
        Assert.Equal(2_000_000m, moved.Value);
        var added = result.Items.Single();
        Assert.Equal(newItemId, added.Id);
        Assert.Null(added.ServiceTypeId);
        Assert.Null(added.Value);
        Assert.DoesNotContain(
            result.Phases.SelectMany(phase => phase.Items).Concat(result.Items), item => item.Id == droppedId);
        Assert.Equal("Renombrada", result.Phases[0].Name);
        Assert.Equal("Supuestos", result.Assumptions);
    }

    [Fact]
    public void ACopyForANewQuotationHasNewIdsAndNoPrices()
    {
        var serviceType = Guid.CreateVersion7();
        var original = ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Guid.CreateVersion7(), "Diseño", true,
                    [
                        new ProjectPlanItem(
                            Guid.CreateVersion7(), "Prototipo", "Con dos rondas",
                            [Hours(Development, 12.5m), Hours(Design, 4m)], serviceType, 2_000_000m)
                    ],
                    5_000_000m,
                    10)
            ],
            [new ProjectPlanItem(Guid.CreateVersion7(), "Suelto", null, [], null, 1_000_000m)],
            "Supuestos",
            "Exclusiones");
        var snapshot = JsonSerializer.Serialize(original);

        var copy = original.CopyForNewQuotation();

        var phase = Assert.Single(copy.Phases);
        Assert.Equal(("Diseño", true, (decimal?)null), (phase.Name, phase.Optional, phase.Price));
        Assert.Equal(10, phase.DurationBusinessDays);
        var item = Assert.Single(phase.Items);
        Assert.Equal(("Prototipo", "Con dos rondas"), (item.Text, item.Detail));
        Assert.Equal([Hours(Development, 12.5m), Hours(Design, 4m)], item.Estimates);
        var loose = Assert.Single(copy.Items);
        Assert.Equal("Suelto", loose.Text);
        Assert.Null(loose.Detail);
        Assert.Empty(loose.Estimates);
        Assert.All(new[] { item, loose }, copied =>
        {
            Assert.Null(copied.ServiceTypeId);
            Assert.Null(copied.Value);
        });
        Assert.Equal(("Supuestos", "Exclusiones"), (copy.Assumptions, copy.Exclusions));
        Guid[] copiedIds = [phase.Id, item.Id, loose.Id];
        Guid[] originalIds = [original.Phases[0].Id, original.Phases[0].Items[0].Id, original.Items[0].Id];
        Assert.Equal(3, copiedIds.Distinct().Count());
        Assert.Empty(copiedIds.Intersect(originalIds));
        Assert.Equal(snapshot, JsonSerializer.Serialize(original));
    }

    [Fact]
    public void AnEmptyScopeCopiesEmpty() =>
        Assert.Equal(ProjectPlanScope.Empty, ProjectPlanScope.Empty.CopyForNewQuotation());

    [Fact]
    public void TwoScopesBuiltApartWithTheSameListsAreEqual()
    {
        ProjectPlanScope Build(Guid phaseId, Guid itemId) => ProjectPlanScope.Create(
            [new ProjectPlanPhase(phaseId, "Fase", true, [new ProjectPlanItem(itemId, "Ítem", "Detalle", [Hours(Development, 3m)])])],
            [],
            "Supuestos",
            "Exclusiones");

        var phaseId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();

        Assert.Equal(Build(phaseId, itemId), Build(phaseId, itemId));
        Assert.Equal(Build(phaseId, itemId).GetHashCode(), Build(phaseId, itemId).GetHashCode());
        Assert.NotEqual(Build(phaseId, itemId), Build(phaseId, Guid.CreateVersion7()));
    }

    [Fact]
    public void ThePlanRoundTripsThroughJsonUnchanged()
    {
        // Las opciones del DbContext (QuotationsDbContext.ProjectPlanJson): Web y enums por nombre.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() },
        };
        var plan = new ProjectPlan(
            "Portal de pacientes",
            "Un portal para agendar citas",
            Guid.CreateVersion7(),
            new DateOnly(2027, 1, 15),
            ProjectQuotationStage.Pricing,
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        Guid.CreateVersion7(), "Fase", true,
                        [new ProjectPlanItem(Guid.CreateVersion7(), "Ítem", "Detalle", [Hours(Development, 12.5m)], Design, 100m)],
                        500m),
                    Lasting("Con duración", 10)
                ],
                [new ProjectPlanItem(Guid.CreateVersion7(), "Suelto", null, [])],
                "Supuestos",
                "Exclusiones"));

        var json = JsonSerializer.Serialize(plan, options);
        var read = JsonSerializer.Deserialize<ProjectPlan>(json, options);

        Assert.Equal(plan, read);
        Assert.Contains("\"stage\":\"Pricing\"", json, StringComparison.Ordinal);
        Assert.Contains("\"durationBusinessDays\":10", json, StringComparison.Ordinal);
        Assert.DoesNotContain("itemCount", json, StringComparison.Ordinal);
        Assert.DoesNotContain("roleIds", json, StringComparison.Ordinal);
    }
}
