using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ProjectClosingTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a9");
    private static readonly Guid CustomerId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid ServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly Guid Item = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 26);

    [Fact]
    public void ClosingADoneProjectRecordsDateAndNote()
    {
        var project = WithStories(StoryColumn.Done, StoryColumn.Done);
        project.PullActivity();
        var version = project.Version;

        project.Close(new DateOnly(2026, 12, 24), "  Entregado  ", Lina, hasRunningTimer: false, Today, Now);

        Assert.Equal(ProjectStatus.Closed, project.Status);
        Assert.True(project.IsFinished);
        Assert.Equal(new DateOnly(2026, 12, 24), project.ClosedOn);
        Assert.Equal("Entregado", project.ClosingNote);
        Assert.Equal(version + 1, project.Version);
        Assert.Empty(project.PullActivity());
        var change = Assert.Single(project.PullStatusChanges());
        Assert.Equal(TenantId, change.TenantId);
        Assert.Equal(project.Id, change.ProjectId);
        Assert.Equal(ProjectStatus.Closed, change.Status);
        Assert.Equal(new DateOnly(2026, 12, 24), change.ClosedOn);
        Assert.Equal("Entregado", change.Reason);
        Assert.Equal(Lina, change.ActorMemberId);
        Assert.Equal(Now, change.OccurredAt);
        Assert.Empty(project.PullStatusChanges());
    }

    [Fact]
    public void ClosingReturnsItsStatusChange()
    {
        var project = Blank();

        var returned = project.Close(Today, null, Lina, hasRunningTimer: false, Today, Now);

        Assert.Same(Assert.Single(project.PullStatusChanges()), returned);
    }

    [Fact]
    public void ABlankClosingNoteIsNoNote()
    {
        var project = Blank();

        project.Close(Today, "   ", Lina, hasRunningTimer: false, Today, Now);

        Assert.Null(project.ClosingNote);
    }

    [Theory]
    [InlineData(StoryColumn.InProgress)]
    [InlineData(StoryColumn.InReview)]
    public void AnOpenStoryHoldsTheClosing(StoryColumn column) =>
        AssertStoriesHoldTheClosing(WithStories(StoryColumn.Done, column));

    [Fact]
    public void AnOpenStoryOutOfScopeHoldsTheClosing()
    {
        var project = Project.CreateFromQuotation(
            TenantId, "Portal", Responsible, new ProjectQuotationOrigin(QuotationId, "COT-0001", CustomerId, "Verde Esencial S.A.S."),
            new QuotedScope([], [new QuotedItem(Item, "Capacitación", null, ServiceType, [])], string.Empty, string.Empty), Responsible, Now);
        project.MoveStory(project.Stories[0].Id, StoryColumn.Done, advancePending: false, Lina, Now);
        var added = project.AddStory("Ajuste", null, ServiceType, Lina, Now);
        Assert.True(added.OutOfScope);

        AssertStoriesHoldTheClosing(project);
    }

    [Fact]
    public void AProjectWithoutStoriesCloses()
    {
        var project = Blank();

        project.Close(Today, null, Lina, hasRunningTimer: false, Today, Now);

        Assert.Equal(ProjectStatus.Closed, project.Status);
    }

    [Fact]
    public void ARunningTimerHoldsTheClosing()
    {
        var done = WithStories(StoryColumn.Done);
        var open = WithStories(StoryColumn.ToDo);

        var timer = Assert.Throws<ProjectsDomainException>(() => done.Close(Today, null, Lina, hasRunningTimer: true, Today, Now));
        var stories = Assert.Throws<ProjectsDomainException>(() => open.Close(Today, null, Lina, hasRunningTimer: true, Today, Now));

        Assert.Equal("projects.project.timer_running", timer.Code);
        Assert.Empty(timer.FieldErrors);
        Assert.Equal("projects.project.stories_open", stories.Code);
        Assert.Equal(ProjectStatus.Active, done.Status);
    }

    [Fact]
    public void AFutureClosingDateIsRejected()
    {
        var project = Blank();

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.Close(new DateOnly(2026, 12, 27), null, Lina, hasRunningTimer: false, Today, Now));

        Assert.Equal("validation.failed", error.Code);
        var field = Assert.Single(error.FieldErrors);
        Assert.Equal("ClosedOn", field.Key);
        Assert.Equal(["La fecha de cierre no puede ser posterior a hoy."], field.Value);
        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Equal(1, project.Version);
        Assert.Empty(project.PullStatusChanges());
    }

    [Fact]
    public void CancellingKeepsTheReason()
    {
        var project = WithStories(StoryColumn.ToDo, StoryColumn.InProgress);
        var version = project.Version;

        project.Cancel("  El cliente no sigue  ", Lina, Now);

        Assert.Equal(ProjectStatus.Cancelled, project.Status);
        Assert.Equal(Now, project.CancelledAt);
        Assert.Equal("El cliente no sigue", project.CancelReason);
        Assert.Null(project.ClosedOn);
        Assert.Equal(version + 1, project.Version);
        var change = Assert.Single(project.PullStatusChanges());
        Assert.Equal(ProjectStatus.Cancelled, change.Status);
        Assert.Equal("El cliente no sigue", change.Reason);
        Assert.Null(change.ClosedOn);
        Assert.Equal(Lina, change.ActorMemberId);
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public void ReopeningClearsTheEnding(ProjectStatus ending)
    {
        var project = In(ending);
        var version = project.Version;

        project.Reopen(Lina, Now);

        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.False(project.IsFinished);
        Assert.Null(project.ClosedOn);
        Assert.Null(project.ClosingNote);
        Assert.Null(project.CancelledAt);
        Assert.Null(project.CancelReason);
        Assert.Equal(version + 1, project.Version);
        var changes = project.PullStatusChanges();
        Assert.Equal([ending, ProjectStatus.Active], changes.Select(change => change.Status));
        Assert.Equal("Motivo", changes[0].Reason);
        Assert.Null(changes[1].Reason);
        Assert.Null(changes[1].ClosedOn);
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public void FinishingAPausedProjectClearsThePause(ProjectStatus ending)
    {
        var project = Blank();
        project.Pause(Lina, Now);

        Finish(project, ending);

        Assert.Equal(ending, project.Status);
        Assert.Null(project.PausedAt);
        Assert.Null(project.PausedByMemberId);
        project.Reopen(Lina, Now);
        Assert.Equal(ProjectStatus.Active, project.Status);
    }

    // La tabla de §2.2: el estado de llegada o el código.
    [Theory]
    [InlineData("pause", ProjectStatus.Active, "Paused")]
    [InlineData("pause", ProjectStatus.Paused, "projects.project.already_paused")]
    [InlineData("pause", ProjectStatus.Closed, "projects.project.invalid_transition")]
    [InlineData("pause", ProjectStatus.Cancelled, "projects.project.invalid_transition")]
    [InlineData("resume", ProjectStatus.Active, "projects.project.not_paused")]
    [InlineData("resume", ProjectStatus.Paused, "Active")]
    [InlineData("resume", ProjectStatus.Closed, "projects.project.invalid_transition")]
    [InlineData("resume", ProjectStatus.Cancelled, "projects.project.invalid_transition")]
    [InlineData("close", ProjectStatus.Active, "Closed")]
    [InlineData("close", ProjectStatus.Paused, "Closed")]
    [InlineData("close", ProjectStatus.Closed, "projects.project.invalid_transition")]
    [InlineData("close", ProjectStatus.Cancelled, "projects.project.invalid_transition")]
    [InlineData("cancel", ProjectStatus.Active, "Cancelled")]
    [InlineData("cancel", ProjectStatus.Paused, "Cancelled")]
    [InlineData("cancel", ProjectStatus.Closed, "projects.project.invalid_transition")]
    [InlineData("cancel", ProjectStatus.Cancelled, "projects.project.invalid_transition")]
    [InlineData("reopen", ProjectStatus.Active, "projects.project.invalid_transition")]
    [InlineData("reopen", ProjectStatus.Paused, "projects.project.invalid_transition")]
    [InlineData("reopen", ProjectStatus.Closed, "Active")]
    [InlineData("reopen", ProjectStatus.Cancelled, "Active")]
    public void OnlyTheTransitionsOfTheTableAreAllowed(string step, ProjectStatus from, string expected)
    {
        var project = In(from);
        var version = project.Version;
        Action act = step switch
        {
            "pause" => () => project.Pause(Lina, Now),
            "resume" => () => project.Resume(Now),
            "close" => () => project.Close(Today, null, Lina, hasRunningTimer: false, Today, Now),
            "cancel" => () => project.Cancel("Motivo", Lina, Now),
            _ => () => project.Reopen(Lina, Now),
        };

        if (expected.StartsWith("projects.", StringComparison.Ordinal))
        {
            var error = Assert.Throws<ProjectsDomainException>(act);
            Assert.Equal(expected, error.Code);
            Assert.Equal(from, project.Status);
            Assert.Equal(version, project.Version);
        }
        else
        {
            act();
            Assert.Equal(expected, project.Status.ToString());
            Assert.Equal(version + 1, project.Version);
        }
    }

    // Los cobros que nacen solos (hitos por fecha y corte mensual): sólo un cancelado deja de generarlos.
    [Theory]
    [InlineData(ProjectStatus.Active, true)]
    [InlineData(ProjectStatus.Paused, true)]
    [InlineData(ProjectStatus.Closed, true)]
    [InlineData(ProjectStatus.Cancelled, false)]
    public void OnlyACancelledProjectStopsChargingItself(ProjectStatus status, bool charged) =>
        Assert.Equal(charged, Project.IsChargedAutomatically(status));

    private static void AssertStoriesHoldTheClosing(Project project)
    {
        var version = project.Version;

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.Close(Today, null, Lina, hasRunningTimer: false, Today, Now));

        Assert.Equal("projects.project.stories_open", error.Code);
        Assert.Equal("1 stories are not done.", error.Message);
        Assert.Empty(error.FieldErrors);
        Assert.Equal(1, project.StoriesOpen);
        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullStatusChanges());
    }

    private static Project Blank() =>
        Project.CreateBlank(TenantId, "Interno", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

    private static Project WithStories(params StoryColumn[] columns)
    {
        var project = Blank();
        foreach (var column in columns)
        {
            var story = project.AddStory("Historia", null, ServiceType, Lina, Now);
            project.MoveStory(story.Id, column, advancePending: false, Lina, Now);
        }

        return project;
    }

    private static Project In(ProjectStatus status)
    {
        var project = Blank();
        if (status == ProjectStatus.Paused)
        {
            project.Pause(Lina, Now);
        }
        else if (status != ProjectStatus.Active)
        {
            Finish(project, status);
        }

        return project;
    }

    private static void Finish(Project project, ProjectStatus ending)
    {
        if (ending == ProjectStatus.Closed)
        {
            project.Close(Today, "Motivo", Lina, hasRunningTimer: false, Today, Now);
        }
        else
        {
            project.Cancel("Motivo", Lina, Now);
        }
    }
}
