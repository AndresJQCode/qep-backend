using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), paso 1: las dependencias entre historias en el agregado.</summary>
public sealed class ProjectStoryDependenciesTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Unknown = Guid.Parse("01900000-0000-7000-8000-000000000999");
    private static readonly DateTimeOffset Created = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 21, 15, 30, 0, TimeSpan.Zero);

    private static Project FourStories()
    {
        var items = Enumerable.Range(1, 4)
            .Select(number => new QuotedItem(Guid.CreateVersion7(), $"Historia {number}", null, null, []))
            .ToArray();
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Actor,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, items)], [], string.Empty, string.Empty),
            null,
            Created);
        project.PullActivity();
        return project;
    }

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private static bool Depend(Project project, int story, params int[] on) =>
        project.SetStoryDependencies(
            Story(project, story).Id, [.. on.Select(number => Story(project, number).Id)], Actor, Later);

    private static int[] DependenciesOf(Project project, int story) =>
    [
        .. Story(project, story).Dependencies
            .Select(dependency => project.Stories.Single(other => other.Id == dependency.DependsOnStoryId).Number)
            .Order(),
    ];

    [Fact]
    public void SettingDependenciesReplacesThePreviousOnes()
    {
        var project = FourStories();
        var version = project.Version;

        Assert.True(Depend(project, 3, 1, 2));

        Assert.Equal([1, 2], DependenciesOf(project, 3));
        Assert.Equal(version + 1, project.Version);
        var row = Assert.Single(project.PullActivity());
        Assert.Equal((Story(project, 3).Id, StoryActivityKind.Edited, Actor), (row.StoryId, row.Kind, row.ActorMemberId));

        Assert.True(Depend(project, 3, 2, 4));

        Assert.Equal([2, 4], DependenciesOf(project, 3));
        Assert.Equal(version + 2, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
        Assert.Equal(Later, Story(project, 3).UpdatedAt);
        row = Assert.Single(project.PullActivity());
        Assert.Equal((Story(project, 3).Id, StoryActivityKind.Edited, Actor), (row.StoryId, row.Kind, row.ActorMemberId));

        Assert.True(Depend(project, 3));

        Assert.Empty(Story(project, 3).Dependencies);
        Assert.Equal(version + 3, project.Version);
        row = Assert.Single(project.PullActivity());
        Assert.Equal((Story(project, 3).Id, StoryActivityKind.Edited, Actor), (row.StoryId, row.Kind, row.ActorMemberId));
    }

    [Fact]
    public void TheSameSetIsNotAChange()
    {
        var project = FourStories();
        Depend(project, 3, 1, 2);
        project.PullActivity();
        var version = project.Version;

        Assert.False(Depend(project, 3, 2, 1));

        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Theory]
    [InlineData("direct", new[] { "DependsOnStoryIds[0]" })]
    [InlineData("pair", new[] { "DependsOnStoryIds[0]" })]
    [InlineData("indirect", new[] { "DependsOnStoryIds[1]" })]
    public void ACycleIsRejected(string shape, string[] keys)
    {
        var project = FourStories();
        var (story, requested) = shape switch
        {
            "direct" => (1, new[] { 1 }),
            "pair" => (2, new[] { 1 }),
            _ => (3, new[] { 4, 1 }),
        };
        if (shape is "pair" or "indirect")
        {
            Depend(project, 1, 2);
        }

        if (shape == "indirect")
        {
            Depend(project, 2, 3);
        }

        project.PullActivity();
        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(() => Depend(project, story, requested));

        Assert.Equal("projects.schedule.dependency_cycle", exception.Code);
        Assert.Equal(keys, exception.FieldErrors.Keys);
        Assert.Empty(Story(project, story).Dependencies);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void TwoPathsAreNotACycle()
    {
        var project = FourStories();
        Depend(project, 2, 1);
        Depend(project, 3, 1);

        Assert.True(Depend(project, 4, 2, 3));

        Assert.Equal([2, 3], DependenciesOf(project, 4));
    }

    [Fact]
    public void ReplacingFreesTheOldPath()
    {
        var project = FourStories();
        Depend(project, 1, 2);
        Depend(project, 1);

        Assert.True(Depend(project, 2, 1));

        Assert.Equal([1], DependenciesOf(project, 2));
    }

    [Fact]
    public void ForeignAndRepeatedStoriesAreMarked()
    {
        var project = FourStories();
        var first = Story(project, 1).Id;
        var version = project.Version;

        var foreign = Assert.Throws<ProjectsDomainException>(
            () => project.SetStoryDependencies(Story(project, 2).Id, [first, Unknown], Actor, Later));
        var repeated = Assert.Throws<ProjectsDomainException>(
            () => project.SetStoryDependencies(Story(project, 2).Id, [first, first], Actor, Later));
        var both = Assert.Throws<ProjectsDomainException>(
            () => project.SetStoryDependencies(first, [first, Unknown], Actor, Later));

        Assert.Equal("validation.failed", foreign.Code);
        Assert.Equal(["DependsOnStoryIds[1]"], foreign.FieldErrors.Keys);
        Assert.Equal("validation.failed", repeated.Code);
        Assert.Equal(["DependsOnStoryIds"], repeated.FieldErrors.Keys);
        Assert.Equal("validation.failed", both.Code);
        Assert.Equal(["DependsOnStoryIds[1]"], both.FieldErrors.Keys);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void APausedProjectRejectsThem()
    {
        var project = FourStories();
        project.Pause(Actor, Created);

        var exception = Assert.Throws<ProjectsDomainException>(() => Depend(project, 1));

        Assert.Equal("projects.project.paused", exception.Code);
    }

    [Fact]
    public void RemovingAStoryRemovesItsDependenciesBothWays()
    {
        var project = Project.CreateBlank(Tenant, "En blanco", Actor, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Created);
        foreach (var title in new[] { "Uno", "Dos", "Tres" })
        {
            project.AddStory(title, null, Guid.CreateVersion7(), Actor, Created);
        }

        Depend(project, 2, 1);
        Depend(project, 3, 2);
        project.PullActivity();
        var version = project.Version;
        var removed = Story(project, 2);

        project.RemoveStory(removed.Id, hasTime: false, Later);

        Assert.Empty(Story(project, 3).Dependencies);
        Assert.Equal(version + 1, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void OtherWritesKeepTheDependencies()
    {
        var project = FourStories();
        Depend(project, 2, 1);
        var story = Story(project, 2);

        project.EditStory(
            story.Id, null, new StoryEdit("Otro título", null, story.EpicId, null, null, []), Actor, Later);
        project.RescheduleStories(
            [new StoryScheduleChange(story.Id, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5))], Actor, Later);
        project.MoveStory(story.Id, StoryColumn.InProgress, false, Actor, Later);

        Assert.Equal([1], DependenciesOf(project, 2));
    }
}
