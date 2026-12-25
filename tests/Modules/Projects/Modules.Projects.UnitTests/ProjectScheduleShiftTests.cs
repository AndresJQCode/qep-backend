using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), §2.2: la regla de choque entre una historia y la que depende de ella, y el corrimiento (§2.5). Días de marzo de 2027, y
/// <c>null</c> es sin fecha.</summary>
public sealed class ProjectScheduleShiftTests
{
    private static DateOnly? March(int? day) => day is { } value ? new DateOnly(2027, 3, value) : null;

    private static StoryScheduleChange Dates(int? start, int? due) => new(Guid.CreateVersion7(), March(start), March(due));

    [Theory]
    // Termina el 5 y empieza el 5.
    [InlineData(1, 5, false, 5, 8, true)]
    // Termina el 5 y empieza el 6, sábado.
    [InlineData(1, 5, false, 6, 8, false)]
    // La anterior sólo tiene inicio, el 5.
    [InlineData(5, null, false, 4, 8, true)]
    [InlineData(5, null, false, 5, 8, true)]
    // La dependiente sólo tiene fecha objetivo, el 5.
    [InlineData(1, 5, false, null, 5, true)]
    // La anterior está hecha: ya terminó.
    [InlineData(null, 5, true, 4, 8, false)]
    // La dependiente está hecha y empezó el 4: choca igual.
    [InlineData(1, 5, false, 4, 5, true)]
    // Sin fechas de un lado no se sabe.
    [InlineData(null, null, false, 4, 8, false)]
    [InlineData(1, 5, false, null, null, false)]
    public void TheClashRuleCoversEveryCase(
        int? previousStart, int? previousDue, bool previousDone, int? start, int? due, bool clashes) =>
        Assert.Equal(
            clashes,
            ProjectScheduleShift.Clash(Dates(start, due), Dates(previousStart, previousDue), previousDone));

    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Created = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly[] NonWorking =
    [
        .. new[] { 6, 7, 13, 14, 20, 21, 22, 27, 28 }.Select(day => new DateOnly(2027, 3, day)),
    ];

    private static Project Stories(int count)
    {
        var items = Enumerable.Range(1, count)
            .Select(number => new QuotedItem(Guid.CreateVersion7(), $"Historia {number}", null, null, []))
            .ToArray();
        return Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Actor,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, items)], [], string.Empty, string.Empty),
            null,
            Created);
    }

    private static Guid Id(Project project, int number) => project.Stories.Single(story => story.Number == number).Id;

    private static StoryScheduleChange Row(Project project, int number, int? start, int? due) =>
        new(Id(project, number), March(start), March(due));

    private static void Stored(Project project, int number, int? start, int? due) =>
        project.RescheduleStories([Row(project, number, start, due)], Actor, Created);

    private static void Depends(Project project, int story, params int[] on) =>
        project.SetStoryDependencies(Id(project, story), [.. on.Select(number => Id(project, number))], Actor, Created);

    private static void Done(Project project, int number) =>
        project.MoveStory(Id(project, number), StoryColumn.Done, false, Actor, Created);

    private static ProjectScheduleShiftResult Shift(Project project, params StoryScheduleChange[] body) =>
        ProjectScheduleShift.Shift(project, body, NonWorking);

    private static ShiftedStory Fixed(Project project, int number, int? start, int? due) =>
        new(Id(project, number), March(start), March(due), false);

    private static ShiftedStory Moved(Project project, int number, int? start, int? due) =>
        new(Id(project, number), March(start), March(due), true);

    private static StoryDependencyConflict Conflict(Project project, int story, int on) =>
        new(Id(project, story), Id(project, on));

    /// <summary>HU-1 1 a 3, HU-2 4 a 5 que depende de HU-1, y HU-3 que depende de HU-2.</summary>
    private static Project Chain(int thirdStart = 8, int thirdDue = 9)
    {
        var project = Stories(3);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 4, 5);
        Stored(project, 3, thirdStart, thirdDue);
        Depends(project, 2, 1);
        Depends(project, 3, 2);
        return project;
    }

    [Fact]
    public void TheChainMovesForwardAndKeepsItsWorkingDays()
    {
        var project = Chain();

        var result = Shift(project, Row(project, 1, 1, 5));

        Assert.Equal(
            [Fixed(project, 1, 1, 5), Moved(project, 2, 8, 9), Moved(project, 3, 10, 11)],
            result.Changes);
        Assert.Empty(result.Conflicts);
        Assert.Equal(March(11), result.StoriesEndOn);
    }

    [Fact]
    public void SlackIsNotTrimmed()
    {
        var project = Chain(15, 16);

        Assert.Equal(
            [Fixed(project, 1, 1, 5), Moved(project, 2, 8, 9)],
            Shift(project, Row(project, 1, 1, 5)).Changes);
        Assert.Equal([Fixed(project, 1, 1, 2)], Shift(project, Row(project, 1, 1, 2)).Changes);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public void TwoPathsGiveTheLatestDate(int firstOfTheFourth, int secondOfTheFourth)
    {
        var project = Stories(4);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 4, 5);
        Stored(project, 3, 4, 9);
        Stored(project, 4, 10, 11);
        Depends(project, 2, 1);
        Depends(project, 3, 1);
        Depends(project, 4, firstOfTheFourth, secondOfTheFourth);

        var result = Shift(project, Row(project, 1, 1, 5));

        Assert.Equal(
            [Fixed(project, 1, 1, 5), Moved(project, 2, 8, 9), Moved(project, 3, 8, 11), Moved(project, 4, 12, 15)],
            result.Changes);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void HolidaysAreSkipped()
    {
        var project = Stories(2);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 18, 19);
        Depends(project, 2, 1);

        var result = Shift(project, Row(project, 1, 1, 19));

        Assert.Equal([Fixed(project, 1, 1, 19), Moved(project, 2, 23, 24)], result.Changes);
    }

    [Theory]
    [InlineData(7, 8)]
    [InlineData(14, 14)]
    public void ARangeWithoutWorkingDaysLastsOne(int storedDue, int expectedDue)
    {
        var project = Stories(2);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 6, storedDue);
        Depends(project, 2, 1);

        var result = Shift(project, Row(project, 1, 1, 6));

        Assert.Equal([Fixed(project, 1, 1, 6), Moved(project, 2, 8, expectedDue)], result.Changes);
    }

    [Theory]
    [InlineData(4, null, 8, null)]
    [InlineData(null, 4, null, 8)]
    public void ASingleDateMovesAlone(int? start, int? due, int? expectedStart, int? expectedDue)
    {
        var project = Stories(2);
        Stored(project, 1, 1, 3);
        Stored(project, 2, start, due);
        Depends(project, 2, 1);

        var result = Shift(project, Row(project, 1, 1, 5));

        Assert.Equal([Fixed(project, 1, 1, 5), Moved(project, 2, expectedStart, expectedDue)], result.Changes);
    }

    [Fact]
    public void DoneAndUndatedStoriesDoNotMove()
    {
        var done = Chain(4, 5);
        Done(done, 2);
        var withDone = Shift(done, Row(done, 1, 1, 5));

        Assert.Equal([Fixed(done, 1, 1, 5)], withDone.Changes);
        Assert.Equal([Conflict(done, 2, 1)], withDone.Conflicts);

        var undated = Chain(4, 5);
        Stored(undated, 2, null, null);
        var withUndated = Shift(undated, Row(undated, 1, 1, 5));

        Assert.Equal([Fixed(undated, 1, 1, 5)], withUndated.Changes);
        Assert.Empty(withUndated.Conflicts);

        var finished = Chain();
        Done(finished, 1);

        Assert.Equal([Fixed(finished, 1, 1, 5)], Shift(finished, Row(finished, 1, 1, 5)).Changes);
    }

    [Fact]
    public void TheRowsOfTheBodyStayAsSent()
    {
        var project = Chain(15, 16);

        var result = Shift(project, Row(project, 1, 1, 5), Row(project, 2, 4, 5));
        var reversed = Shift(project, Row(project, 2, 4, 5), Row(project, 1, 1, 5));

        Assert.Equal([Fixed(project, 1, 1, 5), Fixed(project, 2, 4, 5)], result.Changes);
        Assert.Equal([Conflict(project, 2, 1)], result.Conflicts);
        Assert.Equal([Fixed(project, 2, 4, 5), Fixed(project, 1, 1, 5)], reversed.Changes);
    }

    [Fact]
    public void AnUnrelatedConflictIsLeftAlone()
    {
        var project = Stories(4);
        Stored(project, 1, 1, 3);
        Stored(project, 3, 8, 10);
        Stored(project, 4, 9, 9);
        Depends(project, 4, 3);

        var unrelated = Shift(project, Row(project, 1, 1, 5));
        var touched = Shift(project, Row(project, 3, 8, 10));

        Assert.Equal([Fixed(project, 1, 1, 5)], unrelated.Changes);
        Assert.Empty(unrelated.Conflicts);
        Assert.Equal([Fixed(project, 3, 8, 10), Moved(project, 4, 11, 11)], touched.Changes);
        Assert.Empty(touched.Conflicts);
    }

    [Fact]
    public void ClearingTheDatesPushesNobody()
    {
        var project = Chain(5, 9);

        var result = Shift(project, Row(project, 2, null, null));

        Assert.Equal([Fixed(project, 2, null, null)], result.Changes);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void TheWindowIsNullWithoutAClash()
    {
        var project = Chain();

        Assert.Null(ProjectScheduleShift.CalendarWindow(project, [Row(project, 1, 1, 3)]));
        Assert.Equal(
            new ProjectScheduleRange(new DateOnly(2022, 3, 5), new DateOnly(2032, 3, 5)),
            ProjectScheduleShift.CalendarWindow(project, [Row(project, 1, 1, 5)]));
    }

    [Theory]
    [InlineData(2099)]
    [InlineData(9999)]
    public void AShiftThatDoesNotFitIsRejected(int year)
    {
        var project = Stories(2);
        Stored(project, 2, 4, 5);
        Depends(project, 2, 1);

        var error = Assert.Throws<ProjectsDomainException>(
            () => Shift(project, new StoryScheduleChange(Id(project, 1), null, new DateOnly(year, 12, 31))));

        AssertDoesNotFit(
            error,
            "HU-2 no se puede correr después de HU-1: no cabe en los cinco años anteriores y siguientes a las fechas que cambiaste. "
            + "Revisa las fechas de las dos historias.");
    }

    /// <summary>La fecha culpable está guardada en una anterior que el cuerpo no toca: HU-2 termina en 2062.</summary>
    [Fact]
    public void AFarEndOfAnUntouchedPreviousStoryIsNamed()
    {
        var project = Stories(3);
        Stored(project, 1, 1, 3);
        project.RescheduleStories(
            [new StoryScheduleChange(Id(project, 2), new DateOnly(2062, 3, 1), new DateOnly(2062, 3, 5))], Actor, Created);
        Stored(project, 3, 4, 5);
        Depends(project, 3, 1, 2);

        var error = Assert.Throws<ProjectsDomainException>(() => Shift(project, Row(project, 1, 1, 5)));

        AssertDoesNotFit(
            error,
            "HU-3 no se puede correr después de HU-2: no cabe en los cinco años anteriores y siguientes a las fechas que cambiaste. "
            + "Revisa las fechas de las dos historias.");
    }

    /// <summary>La fecha culpable es el inicio guardado de la dependiente: el año 206.</summary>
    [Fact]
    public void AFarStartOfTheDependentStoryIsNamed()
    {
        var project = Stories(2);
        Stored(project, 1, 1, 3);
        project.RescheduleStories(
            [new StoryScheduleChange(Id(project, 2), new DateOnly(206, 3, 4), new DateOnly(2027, 3, 5))], Actor, Created);
        Depends(project, 2, 1);

        var error = Assert.Throws<ProjectsDomainException>(() => Shift(project, Row(project, 1, 1, 5)));

        AssertDoesNotFit(
            error,
            "HU-2 no se puede correr después de HU-1: no cabe en los cinco años anteriores y siguientes a las fechas que cambiaste. "
            + "Revisa las fechas de las dos historias.");
    }

    private static void AssertDoesNotFit(ProjectsDomainException error, string message)
    {
        Assert.Equal("validation.failed", error.Code);
        Assert.Equal(["Changes"], error.FieldErrors.Keys);
        Assert.Equal([message], error.FieldErrors["Changes"]);
    }
}
