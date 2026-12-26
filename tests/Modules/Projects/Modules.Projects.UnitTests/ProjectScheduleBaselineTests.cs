using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 788), paso 1: la línea base es la copia de las fechas acordadas; hay una sola y fijarla otra vez la
/// reemplaza.</summary>
public sealed class ProjectScheduleBaselineTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid OtherActor = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid ServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly DateTimeOffset Created = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 21, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextDay = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    private static Project FourStories()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Actor,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(
                        Guid.CreateVersion7(),
                        "Diseño",
                        false,
                        true,
                        [
                            new QuotedItem(Guid.CreateVersion7(), "Uno", null, null, []),
                            new QuotedItem(Guid.CreateVersion7(), "Dos", null, null, []),
                            new QuotedItem(Guid.CreateVersion7(), "Tres", null, null, []),
                            new QuotedItem(Guid.CreateVersion7(), "Cuatro", null, null, []),
                        ]),
                ],
                [],
                string.Empty,
                string.Empty),
            null,
            Created);
        project.PullActivity();
        return project;
    }

    private static Project Blank() =>
        Project.CreateBlank(Tenant, "Portal", Actor, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Created);

    private static DateOnly March(int day) => new(2027, 3, day);

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private static void Reschedule(Project project, int number, DateOnly? startDate, DateOnly? dueDate) =>
        project.RescheduleStories([new StoryScheduleChange(Story(project, number).Id, startDate, dueDate)], Actor, Later);

    /// <summary>HU-1 del 1 al 5, HU-2 sólo inicio el 15, HU-3 sólo fecha objetivo el 12 y HU-4 sin fechas, con la actividad vaciada.</summary>
    private static Project Scheduled()
    {
        var project = FourStories();
        Reschedule(project, 1, March(1), March(5));
        Reschedule(project, 2, March(15), null);
        Reschedule(project, 3, null, March(12));
        project.PullActivity();
        return project;
    }

    private static (DateOnly? Start, DateOnly? Due)[] Baselines(Project project) =>
        project.Stories.OrderBy(story => story.Number).Select(story => (story.BaselineStartDate, story.BaselineDueDate)).ToArray();

    [Fact]
    public void TheBaselineCopiesTheDatesOfToday()
    {
        var project = Scheduled();
        var version = project.Version;
        var updated = project.Stories.Select(story => story.UpdatedAt).ToArray();
        Assert.Null(project.ScheduleBaseline);

        project.SetScheduleBaseline(Actor, NextDay);

        Assert.Equal(new ScheduleBaseline(NextDay, Actor, March(15)), project.ScheduleBaseline);
        Assert.Equal(
            [(March(1), March(5)), (March(15), null), (null, March(12)), (null, null)],
            Baselines(project));
        Assert.Equal(version + 1, project.Version);
        Assert.Equal(NextDay, project.UpdatedAt);
        Assert.Empty(project.PullActivity());
        Assert.Equal(updated, project.Stories.Select(story => story.UpdatedAt));
    }

    [Fact]
    public void MovingDatesLeavesTheBaselineAlone()
    {
        var project = Scheduled();
        project.SetScheduleBaseline(Actor, Later);
        var story = Story(project, 1);

        Reschedule(project, 1, March(8), March(19));
        project.EditStory(
            story.Id, null, new StoryEdit("Uno", null, story.EpicId, March(22), March(26), []), Actor, NextDay);
        project.MoveStory(story.Id, StoryColumn.Done, false, Actor, NextDay);

        Assert.Equal((March(1), March(5)), (story.BaselineStartDate, story.BaselineDueDate));
        Assert.Equal(March(15), project.ScheduleBaseline?.EndsOn);
    }

    [Fact]
    public void SettingItAgainReplacesThePreviousOne()
    {
        var project = Scheduled();
        project.SetScheduleBaseline(Actor, Later);
        Reschedule(project, 1, March(3), March(9));
        Reschedule(project, 2, null, null);
        Reschedule(project, 3, null, null);

        project.SetScheduleBaseline(OtherActor, NextDay);

        Assert.Equal(new ScheduleBaseline(NextDay, OtherActor, March(9)), project.ScheduleBaseline);
        Assert.Equal([(March(3), March(9)), (null, null), (null, null), (null, null)], Baselines(project));

        var version = project.Version;
        var again = NextDay.AddHours(1);
        project.SetScheduleBaseline(OtherActor, again);

        Assert.Equal(version + 1, project.Version);
        Assert.Equal(again, project.ScheduleBaseline?.SetAt);
    }

    [Theory]
    [InlineData("no stories")]
    [InlineData("no dates")]
    [InlineData("one date each")]
    public void WithoutAStoryWithBothDatesNothingIsSaved(string scenario)
    {
        var project = scenario == "no stories" ? Blank() : FourStories();
        if (scenario == "one date each")
        {
            Reschedule(project, 1, March(1), null);
            Reschedule(project, 2, null, March(12));
        }

        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => project.SetScheduleBaseline(Actor, NextDay));

        Assert.Equal("projects.schedule.nothing_scheduled", exception.Code);
        Assert.Empty(exception.FieldErrors);
        Assert.Equal(version, project.Version);
        Assert.Null(project.ScheduleBaseline);
    }

    [Fact]
    public void AFailedAttemptKeepsThePreviousOne()
    {
        var project = Scheduled();
        project.SetScheduleBaseline(Actor, Later);
        Reschedule(project, 1, null, March(5));
        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => project.SetScheduleBaseline(OtherActor, NextDay));

        Assert.Equal("projects.schedule.nothing_scheduled", exception.Code);
        Assert.Equal(version, project.Version);
        Assert.Equal(new ScheduleBaseline(Later, Actor, March(15)), project.ScheduleBaseline);
        Assert.Equal(
            [(March(1), March(5)), (March(15), null), (null, March(12)), (null, null)],
            Baselines(project));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APausedProjectRejectsIt(bool somethingScheduled)
    {
        var project = somethingScheduled ? Scheduled() : FourStories();
        project.Pause(Actor, Later);

        var exception = Assert.Throws<ProjectsDomainException>(() => project.SetScheduleBaseline(Actor, NextDay));

        Assert.Equal("projects.project.paused", exception.Code);
        Assert.Null(project.ScheduleBaseline);
    }

    [Fact]
    public void AStoryAddedLaterHasNoBaseline()
    {
        var project = Scheduled();
        project.SetScheduleBaseline(Actor, Later);

        var added = project.AddStory("Nueva", null, ServiceType, Actor, NextDay);

        Assert.Null(added.BaselineStartDate);
        Assert.Null(added.BaselineDueDate);
    }

    [Fact]
    public void RemovingTheLastStoryKeepsTheAgreedEnd()
    {
        var project = Blank();
        var first = project.AddStory("Primera", null, ServiceType, Actor, Created);
        var last = project.AddStory("Última", null, ServiceType, Actor, Created);
        project.RescheduleStories(
            [
                new StoryScheduleChange(first.Id, March(1), March(5)),
                new StoryScheduleChange(last.Id, March(8), March(12)),
            ],
            Actor,
            Later);
        project.SetScheduleBaseline(Actor, Later);

        project.RemoveStory(last.Id, false, NextDay);

        Assert.Equal(March(12), project.ScheduleBaseline?.EndsOn);
        Assert.Equal(March(5), project.StoriesEndOn());
    }
}
