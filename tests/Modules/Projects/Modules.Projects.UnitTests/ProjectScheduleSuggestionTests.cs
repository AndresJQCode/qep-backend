using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 6: las fechas que <c>suggest</c> propone. Los días no laborables son literales: el dominio no lee
/// ningún calendario.</summary>
public sealed class ProjectScheduleSuggestionTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Role = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Created = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    // Jueves.
    private static readonly DateOnly Start = new(2026, 12, 24);

    private static readonly DateOnly[] Holidays =
    [
        new(2026, 12, 25), new(2026, 12, 26), new(2026, 12, 27),
        new(2027, 1, 1), new(2027, 1, 2), new(2027, 1, 3),
        new(2027, 1, 9), new(2027, 1, 10), new(2027, 1, 11),
    ];

    /// <summary>Un ítem de la cotización con esas horas; sin horas, sin estimaciones.</summary>
    private static QuotedItem Item(params decimal[] hours) =>
        new(Guid.CreateVersion7(), "Historia", null, null, [.. hours.Select(value => new QuotedEstimate(Role, value))]);

    private static Project Quoted(QuotedItem[] design, QuotedItem[]? development = null, QuotedItem[]? loose = null)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Actor,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, design),
                    new QuotedPhase(Guid.CreateVersion7(), "Desarrollo", false, true, development ?? []),
                ],
                loose ?? [],
                string.Empty,
                string.Empty),
            null,
            Created);
        project.PullActivity();
        return project;
    }

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private static void AssignToLina(Project project, params int[] numbers)
    {
        foreach (var number in numbers)
        {
            var story = Story(project, number);
            project.EditStory(
                story.Id, Lina, new StoryEdit(story.Title, null, story.EpicId, story.StartDate, story.DueDate, []), Actor, Created);
        }

        project.PullActivity();
    }

    private static (string Key, DateOnly? Start, DateOnly? Due)[] Rows(Project project, ProjectScheduleProposal proposal) =>
        [.. proposal.Changes.Select(change =>
            (project.Stories.Single(story => story.Id == change.StoryId).Key, change.StartDate, change.DueDate))];

    private static string[] KeysOf(Project project, IEnumerable<Guid> ids) =>
        [.. ids.Select(id => project.Stories.Single(story => story.Id == id).Key)];

    private static DateOnly December(int day) => new(2026, 12, day);

    private static DateOnly January(int day) => new(2027, 1, day);

    private const string DoesNotFit =
        "El trabajo no cabe en los cinco años siguientes a esa fecha. Sube las horas por día, revisa los estimados o elige una fecha de inicio anterior.";

    private static void Stored(Project project, int number, int? start, int? due) =>
        project.RescheduleStories(
            [
                new StoryScheduleChange(
                    Story(project, number).Id,
                    start is { } first ? December(first) : null,
                    due is { } last ? December(last) : null),
            ],
            Actor,
            Created);

    private static void Depends(Project project, int number, params int[] on) =>
        project.SetStoryDependencies(
            Story(project, number).Id, [.. on.Select(previous => Story(project, previous).Id)], Actor, Created);

    private static void Done(Project project, int number) =>
        project.MoveStory(Story(project, number).Id, StoryColumn.Done, false, Actor, Created);

    private static StoryDependencyConflict Conflict(Project project, int number, int on) =>
        new(Story(project, number).Id, Story(project, on).Id);

    [Fact]
    public void AStoryStartsTheWorkingDayAfterTheOneItDependsOn()
    {
        var project = Quoted([Item(16)], [Item(8)]);
        Depends(project, 2, 1);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(
            [("HU-1", December(24), December(28)), ("HU-2", December(29), December(29))],
            Rows(project, proposal));
        Assert.Empty(proposal.Conflicts);
    }

    [Fact]
    public void APreviousStoryWithAHigherNumberGoesFirst()
    {
        var project = Quoted([Item(8), Item(16), Item(8)]);
        Depends(project, 1, 2);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(
            [
                ("HU-2", December(24), December(28)),
                ("HU-1", December(29), December(29)),
                ("HU-3", December(30), December(30)),
            ],
            Rows(project, proposal));
    }

    [Fact]
    public void AChainCrossesTheLinesAndLeavesItsGap()
    {
        var project = Quoted([Item(8), Item(16), Item(8), Item(8)]);
        AssignToLina(project, 1, 3, 4);
        Depends(project, 2, 1);
        Depends(project, 3, 2);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        // Lina queda libre el 28 y el 29: la HU-4 no se adelanta a llenar ese hueco.
        Assert.Equal(
            [
                ("HU-1", December(24), December(24)),
                ("HU-2", December(28), December(29)),
                ("HU-3", December(30), December(30)),
                ("HU-4", December(31), December(31)),
            ],
            Rows(project, proposal));
    }

    [Theory]
    [InlineData(28, 29, 30)]
    [InlineData(29, null, 30)]
    [InlineData(null, 29, 30)]
    // Sábado.
    [InlineData(null, 26, 28)]
    [InlineData(null, 24, 28)]
    // Terminó antes de la fecha de inicio: no atrasa nada.
    [InlineData(null, 20, 24)]
    public void ADatedPreviousStoryHoldsTheOneThatDependsOnIt(int? start, int? due, int expected)
    {
        var project = Quoted([Item(8), Item(8)]);
        Stored(project, 1, start, due);
        Depends(project, 2, 1);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal([("HU-2", December(expected), December(expected))], Rows(project, proposal));
    }

    [Theory]
    [InlineData(28, 29)]
    [InlineData(null, null)]
    public void ADonePreviousStoryDoesNotHold(int? start, int? due)
    {
        var project = Quoted([Item(8), Item(8)]);
        if (start is not null)
        {
            Stored(project, 1, start, due);
        }

        Done(project, 1);
        Depends(project, 2, 1);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal([("HU-2", December(24), December(24))], Rows(project, proposal));
    }

    [Fact]
    public void TheLatestPreviousStoryDecides()
    {
        var project = Quoted([Item(8), Item(8), Item(8)]);
        Stored(project, 1, 24, 28);
        Stored(project, 2, 29, 30);
        Depends(project, 3, 1, 2);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal([("HU-3", December(31), December(31))], Rows(project, proposal));
    }

    [Theory]
    [InlineData(28, 29, true)]
    [InlineData(29, 30, false)]
    public void ADatedStoryLeftBeforeItsPreviousOneIsNamed(int start, int due, bool named)
    {
        var project = Quoted([Item(16), Item(8), Item(8), Item(8)]);
        Stored(project, 2, start, due);
        Depends(project, 2, 1);
        // Un choque que ya estaba entre dos historias con fecha: la propuesta no lo nombra.
        Stored(project, 3, 28, 28);
        Stored(project, 4, 28, 28);
        Depends(project, 4, 3);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal([("HU-1", December(24), December(28))], Rows(project, proposal));
        Assert.Equal(named ? [Conflict(project, 2, 1)] : [], proposal.Conflicts);
    }

    [Theory]
    [InlineData("2040-01-02")]
    [InlineData("2031-12-23")]
    public void AFarPreviousStoryIsNamedWhenItDoesNotFit(string dueDate)
    {
        var project = Quoted([Item(8), Item(16)]);
        var due = DateOnly.ParseExact(dueDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        project.RescheduleStories([new StoryScheduleChange(Story(project, 1).Id, null, due)], Actor, Created);
        Depends(project, 2, 1);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(project, Start, 8, []));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["HoursPerDay"], exception.FieldErrors.Keys);
        Assert.Equal(
            [
                "HU-2 no se puede proponer después de HU-1: no cabe en los cinco años siguientes a la fecha de inicio. "
                + "Revisa las fechas de HU-1.",
            ],
            exception.FieldErrors["HoursPerDay"]);
    }

    [Fact]
    public void AProposedPreviousStoryKeepsTheGenericMessage()
    {
        var project = Quoted([Item(1827)], [Item(1)]);
        Depends(project, 2, 1);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(project, Start, 1, []));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal([DoesNotFit], exception.FieldErrors["HoursPerDay"]);
    }

    [Fact]
    public void AStoryThatWouldNotFitWithoutTheSavedDatesKeepsTheGenericMessage()
    {
        var project = Quoted([Item(8), Item(1900)]);
        Stored(project, 1, 24, 24);
        Depends(project, 2, 1);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(project, Start, 1, []));

        Assert.Equal([DoesNotFit], exception.FieldErrors["HoursPerDay"]);
    }

    [Fact]
    public void AFarDatedStoryIsNamedThroughTheProposedStoriesThatDependOnIt()
    {
        var project = Quoted([Item(8), Item(8)], [Item(8)]);
        FarDate(project, 1);
        Depends(project, 2, 1);
        Depends(project, 3, 2);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(project, Start, 8, []));

        Assert.Equal([DoesNotFitAfterHu1("HU-3")], exception.FieldErrors["HoursPerDay"]);
    }

    [Fact]
    public void AFarDatedStoryIsNamedForTheStoryThatItsLineLeftOut()
    {
        var project = Quoted([Item(8), Item(8), Item(8)]);
        FarDate(project, 1);
        // La HU-3 no depende de nadie: la deja sin cupo su fila, que la HU-2 corrió.
        Depends(project, 2, 1);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(project, Start, 8, []));

        Assert.Equal([DoesNotFitAfterHu1("HU-3")], exception.FieldErrors["HoursPerDay"]);
    }

    /// <summary>Le pone a la historia como fecha objetivo el penúltimo día de la ventana: detrás de ella cabe un solo día.</summary>
    private static void FarDate(Project project, int number) =>
        project.RescheduleStories(
            [new StoryScheduleChange(Story(project, number).Id, null, new DateOnly(2031, 12, 23))], Actor, Created);

    private static string DoesNotFitAfterHu1(string key) =>
        $"{key} no se puede proponer después de HU-1: no cabe en los cinco años siguientes a la fecha de inicio. Revisa las fechas de HU-1.";

    [Fact]
    public void EachAssigneeAndEachUnassignedEpicIsItsOwnLine()
    {
        var project = Quoted([Item(16), Item(4), Item(12)], [Item(8.5m), Item(8)], [Item()]);
        var design = project.Epics.Single(epic => epic.Name == "Diseño").Id;
        Assert.Equal(design, Story(project, 1).EpicId);
        project.AddStory("Agregada", null, Guid.CreateVersion7(), Actor, Created);
        AssignToLina(project, 1, 4);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(
            [
                ("HU-1", December(24), December(28)),
                ("HU-2", December(24), December(24)),
                ("HU-3", December(28), December(29)),
                ("HU-4", December(29), December(30)),
                ("HU-5", December(24), December(24)),
                ("HU-6", December(24), December(24)),
                ("HU-7", December(28), December(28)),
            ],
            Rows(project, proposal));
        Assert.Equal(["HU-6", "HU-7"], KeysOf(project, proposal.WithoutEstimate));
    }

    [Fact]
    public void AnAssigneeWhoIsNoLongerAMemberIsStillItsOwnLine()
    {
        var project = Quoted([Item(8), Item(8), Item(8)]);
        // La propuesta no consulta membresías: una historia puede seguir asignada a quien ya salió.
        var former = Guid.Parse("01900000-0000-7000-8000-0000000000f9");
        foreach (var number in new[] { 1, 2 })
        {
            var story = Story(project, number);
            project.EditStory(story.Id, former, new StoryEdit(story.Title, null, story.EpicId, null, null, []), Actor, Created);
        }

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(
            [("HU-1", December(24), December(24)), ("HU-2", December(28), December(28)), ("HU-3", December(24), December(24))],
            Rows(project, proposal));
    }

    [Fact]
    public void TheOrderFollowsTheEpicsAndThenTheNumber()
    {
        var project = Quoted([Item(16), Item(4), Item(12)], [Item(8.5m), Item(8)], [Item()]);
        var design = project.Epics.Single(epic => epic.Name == "Diseño").Id;
        project.AddStory("Agregada", design, Guid.CreateVersion7(), Actor, Created);
        AssignToLina(project, 1, 4, 7);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        var rows = Rows(project, proposal);
        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-7", "HU-4", "HU-5", "HU-6"], rows.Select(row => row.Key));
        Assert.Equal(("HU-7", December(29), December(29)), rows[3]);
        Assert.Equal(("HU-4", December(30), December(31)), rows[4]);
    }

    [Theory]
    [InlineData("8", 8, "2026-12-24")]
    [InlineData("8.01", 8, "2026-12-25")]
    [InlineData("0.5", 8, "2026-12-24")]
    [InlineData("16", 8, "2026-12-25")]
    [InlineData("10", 3, "2026-12-27")]
    [InlineData("24", 24, "2026-12-24")]
    [InlineData("5", 1, "2026-12-28")]
    public void TheDurationRoundsUpToWorkingDays(string hours, int hoursPerDay, string lastDay)
    {
        var project = Quoted([Item(decimal.Parse(hours, System.Globalization.CultureInfo.InvariantCulture))]);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, hoursPerDay, []);

        var change = Assert.Single(proposal.Changes);
        Assert.Equal(Start, change.StartDate);
        Assert.Equal(DateOnly.ParseExact(lastDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), change.DueDate);
    }

    [Theory]
    [InlineData("2026-12-26", "2026-12-28")]
    [InlineData("2027-01-01", "2027-01-04")]
    public void ANonWorkingStartMovesToTheNextWorkingDay(string startsOn, string expected)
    {
        var project = Quoted([Item(8)]);
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        var proposal = ProjectScheduleSuggestion.Propose(
            project, DateOnly.ParseExact(startsOn, "yyyy-MM-dd", culture), 8, Holidays);

        var change = Assert.Single(proposal.Changes);
        Assert.Equal(DateOnly.ParseExact(expected, "yyyy-MM-dd", culture), change.StartDate);
        Assert.Equal(change.StartDate, change.DueDate);
    }

    [Fact]
    public void NoProposedDateFallsOnANonWorkingDay()
    {
        var project = Quoted([.. Enumerable.Range(0, 7).Select(_ => Item(12))]);
        AssignToLina(project, 1, 2, 3, 4, 5, 6, 7);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(January(15), proposal.Changes[^1].DueDate);
        Assert.All(proposal.Changes, change =>
        {
            Assert.DoesNotContain(change.StartDate!.Value, Holidays);
            Assert.DoesNotContain(change.DueDate!.Value, Holidays);
        });
    }

    [Fact]
    public void OnlyUndatedStoriesNotDoneAreProposed()
    {
        var project = Quoted([Item(), Item(), Item(), Item(), Item(8)]);
        project.RescheduleStories(
            [
                new StoryScheduleChange(Story(project, 1).Id, January(4), January(5)),
                new StoryScheduleChange(Story(project, 2).Id, January(4), null),
                new StoryScheduleChange(Story(project, 3).Id, null, January(5)),
            ],
            Actor,
            Created);
        project.MoveStory(Story(project, 4).Id, StoryColumn.Done, false, Actor, Created);
        // La HU-1 ya tiene fechas y es de Lina: no corre la siguiente de Lina.
        AssignToLina(project, 1, 5);

        var proposal = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal([("HU-5", December(24), December(24))], Rows(project, proposal));
        Assert.Empty(proposal.WithoutEstimate);
    }

    [Fact]
    public void TheProposalIsTheSameTwice()
    {
        var project = Quoted([Item(16), Item()], [Item(8)]);
        AssignToLina(project, 1, 3);
        var version = project.Version;

        var first = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);
        var second = ProjectScheduleSuggestion.Propose(project, Start, 8, Holidays);

        Assert.Equal(first.Changes, second.Changes);
        Assert.Equal(first.WithoutEstimate, second.WithoutEstimate);
        Assert.Equal(version, project.Version);
        Assert.All(project.Stories, story =>
        {
            Assert.Null(story.StartDate);
            Assert.Null(story.DueDate);
        });
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void WorkThatDoesNotFitInFiveYearsIsRejected()
    {
        var fits = ProjectScheduleSuggestion.Propose(Quoted([Item(1827)]), Start, 1, []);

        Assert.Equal(new DateOnly(2031, 12, 24), Assert.Single(fits.Changes).DueDate);
        foreach (var item in new[] { Item(1828), Item([.. Enumerable.Repeat(10_000m, 20)]) })
        {
            var exception = Assert.Throws<ProjectsDomainException>(
                () => ProjectScheduleSuggestion.Propose(Quoted([item]), Start, 1, []));
            Assert.Equal("validation.failed", exception.Code);
            Assert.Equal(["HoursPerDay"], exception.FieldErrors.Keys);
            Assert.Equal([DoesNotFit], exception.FieldErrors["HoursPerDay"]);
        }
    }

    [Fact]
    public void TheLastDatesDoNotOverflow()
    {
        var last = new DateOnly(9999, 12, 31);

        Assert.Equal(new ProjectScheduleRange(last, last), ProjectScheduleSuggestion.CalendarWindow(last));
        var change = Assert.Single(ProjectScheduleSuggestion.Propose(Quoted([Item(8)]), last, 8, []).Changes);
        Assert.Equal(last, change.StartDate);
        Assert.Equal(last, change.DueDate);
        var exception = Assert.Throws<ProjectsDomainException>(
            () => ProjectScheduleSuggestion.Propose(Quoted([Item(16)]), last, 8, []));
        Assert.Equal(["HoursPerDay"], exception.FieldErrors.Keys);
        Assert.Equal([DoesNotFit], exception.FieldErrors["HoursPerDay"]);
    }
}
