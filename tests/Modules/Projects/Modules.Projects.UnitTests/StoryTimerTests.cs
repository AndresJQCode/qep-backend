using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class StoryTimerTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid WorkshopsItem = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    private static readonly Guid ProcessMapItem = Guid.Parse("01900000-0000-7000-8000-000000000d02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid CustomerId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private static QuotedItem Item(Guid id, string text) =>
        new(id, text, null, null, [new QuotedEstimate(Developer, 8m)]);

    private static Project Create() =>
        Project.CreateFromQuotation(
            TenantId,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", CustomerId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item(WorkshopsItem, "Talleres con el cliente"), Item(ProcessMapItem, "Mapa de procesos")])],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);

    [Fact]
    public void StartingATimerDoesNotTouchTheProject()
    {
        var project = Create();
        var hu1 = project.Stories[0].Id;

        var timer = project.StartTimer(hu1, Walter, Now);

        Assert.Equal(hu1, timer.StoryId);
        Assert.Equal(project.Id, timer.ProjectId);
        Assert.Equal(TenantId, timer.TenantId);
        Assert.Equal(Walter, timer.MemberId);
        Assert.Equal(Now, timer.StartedAt);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void StartingOnAPausedProjectIs422Paused()
    {
        var project = Create();
        project.Pause(null, Now);

        var error = Assert.Throws<ProjectsDomainException>(() => project.StartTimer(project.Stories[0].Id, Walter, Now));

        Assert.Equal("projects.project.paused", error.Code);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 1)]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(1510, 26)]
    [InlineData(-5, 1)]
    public void MinutesRoundUpWithAMinimumOfOne(int seconds, int expected)
    {
        var stopped = Now.AddSeconds(seconds);

        Assert.Equal(expected, StoryTimer.RoundedMinutes(Now, stopped));
    }

    [Fact]
    public void StoppingCreatesATimerEntryOnTheStartDate()
    {
        var project = Create();
        var hu1 = project.Stories[0].Id;
        var timer = project.StartTimer(hu1, Walter, Now);

        var entry = timer.Stop(Now.AddMinutes(40), new DateOnly(2026, 12, 19));

        Assert.Equal(TimeEntrySource.Timer, entry.Source);
        Assert.Equal(40, entry.Minutes);
        Assert.Equal(new DateOnly(2026, 12, 19), entry.Date);
        Assert.Null(entry.Note);
        Assert.Equal(Walter, entry.MemberId);
        Assert.Equal(hu1, entry.StoryId);
        Assert.Equal(project.Id, entry.ProjectId);
        Assert.Equal(TenantId, entry.TenantId);
        Assert.Equal(1, entry.Version);
    }

    [Fact]
    public void StoppingWorksOnAPausedProject()
    {
        var project = Create();
        var timer = project.StartTimer(project.Stories[0].Id, Walter, Now);
        project.Pause(null, Now.AddMinutes(5));

        var entry = timer.Stop(Now.AddMinutes(10), new DateOnly(2026, 12, 20));

        Assert.Equal(10, entry.Minutes);
    }

    [Fact]
    public void ATimerEntryCanPass1440Minutes()
    {
        var project = Create();
        var timer = project.StartTimer(project.Stories[0].Id, Walter, Now);

        var entry = timer.Stop(Now.AddHours(30), new DateOnly(2026, 12, 20));

        Assert.Equal(1800, entry.Minutes);
    }
}
