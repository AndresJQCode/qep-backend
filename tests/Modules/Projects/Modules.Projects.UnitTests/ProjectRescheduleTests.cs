using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 1: guardar varias fechas del cronograma es todo o nada y sube la versión una sola vez.</summary>
public sealed class ProjectRescheduleTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Created = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 21, 15, 30, 0, TimeSpan.Zero);

    private static Project ThreeStories()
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

    private static DateOnly March(int day) => new(2027, 3, day);

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private static StoryScheduleChange Change(Project project, int number, DateOnly? startDate, DateOnly? dueDate) =>
        new(Story(project, number).Id, startDate, dueDate);

    [Fact]
    public void SeveralStoriesChangeWithASingleVersion()
    {
        var project = ThreeStories();
        var version = project.Version;

        var edits = project.RescheduleStories(
            [
                Change(project, 1, March(1), March(5)),
                Change(project, 2, March(2), null),
                Change(project, 3, null, March(9)),
            ],
            Actor,
            Later);

        Assert.Equal(version + 1, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
        Assert.Equal([March(1), March(2), null], [Story(project, 1).StartDate, Story(project, 2).StartDate, Story(project, 3).StartDate]);
        Assert.Equal([March(5), null, March(9)], [Story(project, 1).DueDate, Story(project, 2).DueDate, Story(project, 3).DueDate]);
        var activity = project.PullActivity();
        Assert.Equal(3, activity.Count);
        Assert.All(activity, row =>
        {
            Assert.Equal(StoryActivityKind.Edited, row.Kind);
            Assert.Equal(Actor, row.ActorMemberId);
        });
        Assert.Equal([Story(project, 1).Id, Story(project, 2).Id, Story(project, 3).Id], edits.Select(edit => edit.StoryId));
        Assert.Equal([StoryEditField.StartDate, StoryEditField.DueDate], edits[0].Fields);
        Assert.Equal([StoryEditField.StartDate], edits[1].Fields);
        Assert.Equal([StoryEditField.DueDate], edits[2].Fields);
    }

    [Fact]
    public void OneBadRowLeavesEveryStoryUntouched()
    {
        var project = ThreeStories();
        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => project.RescheduleStories(
            [
                Change(project, 1, March(1), March(5)),
                new StoryScheduleChange(Guid.CreateVersion7(), March(1), March(2)),
                Change(project, 3, March(20), March(19)),
            ],
            Actor,
            Later));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Changes[1].StoryId", "Changes[2].StartDate"], exception.FieldErrors.Keys.Order(StringComparer.Ordinal));
        Assert.Null(Story(project, 1).StartDate);
        Assert.Null(Story(project, 1).DueDate);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void AStoryOfAnotherProjectIsRejected()
    {
        var project = ThreeStories();
        var other = ThreeStories();
        var version = project.Version;
        var otherVersion = other.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => project.RescheduleStories(
            [Change(project, 1, March(1), March(5)), Change(other, 2, March(1), March(5))], Actor, Later));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Changes[1].StoryId"], exception.FieldErrors.Keys);
        Assert.All(project.Stories.Concat(other.Stories), story =>
        {
            Assert.Null(story.StartDate);
            Assert.Null(story.DueDate);
        });
        Assert.Equal(version, project.Version);
        Assert.Equal(otherVersion, other.Version);
        Assert.Empty(project.PullActivity());
        Assert.Empty(other.PullActivity());
    }

    [Fact]
    public void ARepeatedStoryIsRejected()
    {
        var project = ThreeStories();
        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => project.RescheduleStories(
            [Change(project, 1, March(1), null), Change(project, 1, March(2), null)], Actor, Later));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Changes"], exception.FieldErrors.Keys);
        Assert.Null(Story(project, 1).StartDate);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void OnlyTheStoriesThatChangeLeaveActivity()
    {
        var project = ThreeStories();
        project.RescheduleStories([Change(project, 1, March(1), March(5))], Actor, Created);
        project.PullActivity();
        var version = project.Version;
        StoryScheduleChange[] changes = [Change(project, 1, March(1), March(5)), Change(project, 2, March(3), March(4))];

        var edits = project.RescheduleStories(changes, Actor, Later);

        Assert.Equal(Story(project, 2).Id, Assert.Single(edits).StoryId);
        Assert.Equal(Story(project, 2).Id, Assert.Single(project.PullActivity()).StoryId);
        Assert.Equal(version + 1, project.Version);

        var repeated = project.RescheduleStories(changes, Actor, Later.AddHours(1));

        Assert.Empty(repeated);
        Assert.Empty(project.PullActivity());
        Assert.Equal(version + 1, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
    }

    [Fact]
    public void NullDatesClearThem()
    {
        var project = ThreeStories();
        project.RescheduleStories([Change(project, 1, March(1), March(5))], Actor, Created);

        var edits = project.RescheduleStories([Change(project, 1, null, null)], Actor, Later);

        Assert.Null(Story(project, 1).StartDate);
        Assert.Null(Story(project, 1).DueDate);
        Assert.Equal([StoryEditField.StartDate, StoryEditField.DueDate], Assert.Single(edits).Fields);
    }

    [Fact]
    public void ADoneStoryCanBeRescheduled()
    {
        var project = ThreeStories();
        project.MoveStory(Story(project, 1).Id, StoryColumn.Done, false, Actor, Created);

        project.RescheduleStories([Change(project, 1, March(1), March(5))], Actor, Later);

        Assert.Equal(March(1), Story(project, 1).StartDate);
        Assert.Equal(StoryColumn.Done, Story(project, 1).Column);
    }

    [Fact]
    public void APausedProjectRejectsTheChangesEvenWithoutChanges()
    {
        var project = ThreeStories();
        project.Pause(Actor, Created);

        var exception = Assert.Throws<ProjectsDomainException>(() => project.RescheduleStories([], Actor, Later));

        Assert.Equal("projects.project.paused", exception.Code);
    }
}
