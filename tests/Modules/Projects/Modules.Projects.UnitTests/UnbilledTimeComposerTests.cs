using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 648), criterios B-2 a B-5: la vista de horas sin cobrar armada con lo que dan las consultas agrupadas. Los
/// esperados son literales; el valor se redondea por registro y se suma ya redondeado.</summary>
public sealed class UnbilledTimeComposerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Alpha = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Beta = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000d2");
    private static readonly Guid Pablo = Guid.Parse("01900000-0000-7000-8000-0000000000d3");
    private static readonly DateOnly Cut = new(2026, 11, 30);

    private static readonly Dictionary<Guid, string> Names = new()
    {
        [Walter] = "Walter Trabajador",
        [Lina] = "Lina Líder",
        [Pablo] = "Pablo Sin Rol",
    };

    // Un proyecto en la moneda dada, con la tarifa de Desarrollo y a Walter y a Lina con ese rol; Pablo no tiene rol.
    private static UnbilledProjectInfo Project(string name, string currency, decimal rate, DateOnly lastCut)
    {
        var role = ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", rate)), "COP", false, 1, DateTimeOffset.UtcNow);
        var rates = new ProjectMemberRates(
            new ProjectRateCard([role], new Dictionary<Guid, decimal>()),
            new Dictionary<Guid, Guid> { [Walter] = Developer, [Lina] = Developer },
            currency,
            currency);
        return new UnbilledProjectInfo(name, rates, currency, lastCut);
    }

    private static UnbilledTimeGroup Group(
        Guid project, Guid member, int minutes, int count, DateOnly oldest, bool billable = true) =>
        new(project, member, billable, minutes, count, oldest);

    private static UnbilledTimeDto Compose(
        IReadOnlyList<UnbilledTimeGroup> groups,
        IReadOnlyDictionary<Guid, UnbilledProjectInfo> projects,
        OldestUnbilledEntry? oldest = null,
        IReadOnlyCollection<Guid>? optionMembers = null) =>
        UnbilledTimeComposer.Compose(groups, oldest, projects, optionMembers ?? [], Names);

    [Fact]
    public void TheValueAddsEachRecordAlreadyRoundedAndNotTheRoundedTotal()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo> { [Alpha] = Project("Alfa", "COP", 100_000m, Cut) };

        // Tres registros de 10 minutos a 100 000 la hora: cada uno vale 16 666,67 y juntos 50 000,01; los 30 minutos de un solo registro darían 50 000.
        var view = Compose([Group(Alpha, Walter, 10, 3, new DateOnly(2026, 12, 1))], projects);

        var row = Assert.Single(view.Items);
        Assert.Equal(30, row.Minutes);
        Assert.Equal([new UnbilledTimeValueDto("COP", 50_000.01m)], row.Values);
        Assert.Equal([new UnbilledTimeValueDto("COP", 50_000.01m)], view.Totals.Values);
        Assert.Equal(30, view.Totals.Minutes);
    }

    [Fact]
    public void AMemberWithoutARoleCountsMinutesAndAddsNoValue()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo> { [Alpha] = Project("Alfa", "COP", 120_000m, Cut) };

        var view = Compose(
            [Group(Alpha, Walter, 60, 1, new DateOnly(2026, 12, 2)), Group(Alpha, Pablo, 45, 2, new DateOnly(2026, 12, 3))], projects);

        var pablo = view.Items.Single(row => row.MemberId == Pablo);
        Assert.Equal(90, pablo.Minutes);
        Assert.Equal(90, pablo.UnpricedMinutes);
        Assert.Empty(pablo.Values);
        Assert.Equal(90, view.Totals.UnpricedMinutes);
        Assert.Equal(150, view.Totals.Minutes);
        Assert.Equal([new UnbilledTimeValueDto("COP", 120_000m)], view.Totals.Values);
    }

    [Fact]
    public void NonBillableMinutesGoApartAndAMemberWithOnlyThoseStillAppears()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo> { [Alpha] = Project("Alfa", "COP", 120_000m, Cut) };

        var view = Compose(
            [Group(Alpha, Walter, 60, 1, new DateOnly(2026, 12, 2)), Group(Alpha, Lina, 30, 4, new DateOnly(2026, 11, 20), billable: false)],
            projects);

        var lina = view.Items.Single(row => row.MemberId == Lina);
        Assert.Equal(0, lina.Minutes);
        Assert.Equal(120, lina.NonBillableMinutes);
        Assert.Null(lina.OldestDate);
        Assert.False(lina.Overdue);
        Assert.Empty(lina.Values);
        Assert.Equal(60, view.Totals.Minutes);
        Assert.Equal(120, view.Totals.NonBillableMinutes);
        Assert.Equal(new DateOnly(2026, 12, 2), view.Items.Single(row => row.MemberId == Walter).OldestDate);
    }

    [Theory]
    [InlineData("2026-11-30", true)]
    [InlineData("2026-11-29", true)]
    [InlineData("2026-12-01", false)]
    public void AnHourOnOrBeforeTheLastCutOfItsProjectIsOverdue(string oldest, bool overdue)
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo> { [Alpha] = Project("Alfa", "COP", 120_000m, Cut) };

        var view = Compose([Group(Alpha, Walter, 60, 1, DateOnly.Parse(oldest, System.Globalization.CultureInfo.InvariantCulture))], projects);

        Assert.Equal(overdue, Assert.Single(view.Items).Overdue);
    }

    [Fact]
    public void TheCutOfEachProjectDecidesItsOwnHours()
    {
        // Alfa ya cortó el 30 de noviembre; Beta (corte el día 15) cortó el 15 de diciembre. Una hora del 5 de diciembre está vencida en Beta y no en Alfa.
        var projects = new Dictionary<Guid, UnbilledProjectInfo>
        {
            [Alpha] = Project("Alfa", "COP", 120_000m, Cut),
            [Beta] = Project("Beta", "COP", 120_000m, new DateOnly(2026, 12, 15)),
        };
        var day = new DateOnly(2026, 12, 5);

        var inAlpha = Compose([Group(Alpha, Walter, 60, 1, day)], projects);
        var inBeta = Compose([Group(Beta, Walter, 60, 1, day)], projects);
        var both = Compose([Group(Alpha, Walter, 60, 1, day), Group(Beta, Walter, 60, 1, day)], projects);

        Assert.False(Assert.Single(inAlpha.Items).Overdue);
        Assert.True(Assert.Single(inBeta.Items).Overdue);
        Assert.True(Assert.Single(both.Items).Overdue);
        Assert.Equal(["Alfa", "Beta"], Assert.Single(both.Items).Projects.Select(project => project.Name));
    }

    [Fact]
    public void ValuesAreListedByCurrencyAndAProjectWithoutRatesAddsNoCurrency()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo>
        {
            [Alpha] = Project("Alfa", "USD", 50m, Cut),
            [Beta] = Project("Beta", "COP", 120_000m, Cut),
        };

        // Pablo no tiene rol en ninguno: sus horas no inventan una moneda en cero.
        var view = Compose(
            [
                Group(Alpha, Walter, 60, 1, new DateOnly(2026, 12, 2)),
                Group(Beta, Walter, 30, 1, new DateOnly(2026, 12, 2)),
                Group(Alpha, Pablo, 60, 1, new DateOnly(2026, 12, 2)),
            ],
            projects);

        Assert.Equal([new UnbilledTimeValueDto("COP", 60_000m), new UnbilledTimeValueDto("USD", 50m)], view.Totals.Values);
        Assert.Equal([new UnbilledTimeValueDto("COP", 60_000m), new UnbilledTimeValueDto("USD", 50m)], view.Items.Single(row => row.MemberId == Walter).Values);
        Assert.Empty(view.Items.Single(row => row.MemberId == Pablo).Values);
    }

    [Fact]
    public void TheOldestHourCarriesItsPersonProjectAndStory()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo> { [Alpha] = Project("Alfa", "COP", 120_000m, Cut) };
        var story = Guid.Parse("01900000-0000-7000-8000-0000000000e1");

        var view = Compose(
            [Group(Alpha, Lina, 60, 1, new DateOnly(2026, 10, 3))],
            projects,
            new OldestUnbilledEntry(new DateOnly(2026, 10, 3), Lina, Alpha, story, 7));

        var oldest = Assert.IsType<UnbilledTimeOldestDto>(view.Totals.Oldest);
        Assert.Equal(new DateOnly(2026, 10, 3), oldest.Date);
        Assert.Equal(Lina, oldest.MemberId);
        Assert.Equal("Lina Líder", oldest.MemberName);
        Assert.Equal(Alpha, oldest.ProjectId);
        Assert.Equal(story, oldest.StoryId);
        Assert.Equal("HU-7", oldest.StoryKey);
    }

    [Fact]
    public void RowsAndOptionsAreSortedByNameAndTheOptionsDoNotDependOnTheRows()
    {
        var projects = new Dictionary<Guid, UnbilledProjectInfo>
        {
            [Beta] = Project("Beta", "COP", 120_000m, Cut),
            [Alpha] = Project("Alfa", "COP", 120_000m, Cut),
        };

        // Sólo Walter trabajó en el filtro, pero Lina y Pablo siguen en las opciones.
        var view = Compose([Group(Beta, Walter, 60, 1, new DateOnly(2026, 12, 2))], projects, optionMembers: [Walter, Pablo, Lina]);

        Assert.Equal(["Alfa", "Beta"], view.ProjectOptions.Select(option => option.Name));
        Assert.Equal(["Lina Líder", "Pablo Sin Rol", "Walter Trabajador"], view.MemberOptions.Select(option => option.Name));
        Assert.Equal([Walter], view.Items.Select(row => row.MemberId));
    }

    [Fact]
    public void AnEmptyViewTravelsCompleteAndWithoutNulls()
    {
        var view = Compose([], new Dictionary<Guid, UnbilledProjectInfo>());

        Assert.Equal(0, view.Totals.Minutes);
        Assert.Empty(view.Totals.Values);
        Assert.Equal(0, view.Totals.UnpricedMinutes);
        Assert.Equal(0, view.Totals.NonBillableMinutes);
        Assert.Null(view.Totals.Oldest);
        Assert.Empty(view.Items);
        Assert.Empty(view.ProjectOptions);
        Assert.Empty(view.MemberOptions);
    }
}
