using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class TimeEntryTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid WorkshopsItem = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    private static readonly Guid ProcessMapItem = Guid.Parse("01900000-0000-7000-8000-000000000d02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid CustomerId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private static QuotedItem Item(Guid id, string text) =>
        new(id, text, null, null, [new QuotedEstimate(Developer, 8m)]);

    private static Project Create(string name = "Portal de pacientes") =>
        Project.CreateFromQuotation(
            TenantId,
            name,
            Responsible,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", CustomerId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item(WorkshopsItem, "Talleres con el cliente"), Item(ProcessMapItem, "Mapa de procesos")])],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);

    private static Guid Hu1(Project project) => project.Stories[0].Id;

    [Fact]
    public void LoggingTimeCreatesAManualEntryWithoutTouchingTheProject()
    {
        var project = Create();
        project.PullActivity();

        var entry = project.LogTime(Hu1(project), Walter, new TimeEntryValues(new DateOnly(2026, 12, 19), 90, "  Taller con el cliente  "), Today, Now);

        Assert.Equal(TimeEntrySource.Manual, entry.Source);
        Assert.Equal(90, entry.Minutes);
        Assert.Equal("Taller con el cliente", entry.Note);
        Assert.Equal(new DateOnly(2026, 12, 19), entry.Date);
        Assert.Equal(Walter, entry.MemberId);
        Assert.Equal(project.Id, entry.ProjectId);
        Assert.Equal(TenantId, entry.TenantId);
        Assert.Equal(Hu1(project), entry.StoryId);
        Assert.Equal(1, entry.Version);
        Assert.Equal(1, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void ABlankNoteIsStoredAsNull()
    {
        var project = Create();

        var entry = project.LogTime(Hu1(project), Walter, new TimeEntryValues(Today, 30, "   "), Today, Now);

        Assert.Null(entry.Note);
    }

    [Fact]
    public void TodayIsAllowedAndTomorrowIs422FutureDate()
    {
        var project = Create();

        var today = project.LogTime(Hu1(project), Walter, new TimeEntryValues(Today, 30, null), Today, Now);
        var error = Assert.Throws<ProjectsDomainException>(
            () => project.LogTime(Hu1(project), Walter, new TimeEntryValues(new DateOnly(2026, 12, 21), 30, null), Today, Now));

        Assert.Equal(Today, today.Date);
        Assert.Equal("projects.time_entry.future_date", error.Code);
        Assert.True(error.FieldErrors.ContainsKey("Date"));
    }

    [Fact]
    public void EditingReturnsTheChangedFieldsInContractOrderAndBumpsTheVersion()
    {
        var project = Create();
        var entry = project.LogTime(Hu1(project), Walter, new TimeEntryValues(new DateOnly(2026, 12, 19), 90, "Taller"), Today, Now);

        var changed = project.EditTimeEntry(entry, new TimeEntryValues(new DateOnly(2026, 12, 19), 120, "Taller largo"), Today, Now.AddHours(1), null);

        Assert.Equal([TimeEntryField.Minutes, TimeEntryField.Note], changed);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddHours(1), entry.UpdatedAt);
        Assert.Equal(120, entry.Minutes);

        var same = project.EditTimeEntry(entry, new TimeEntryValues(new DateOnly(2026, 12, 19), 120, "Taller largo"), Today, Now.AddHours(2), null);
        Assert.Empty(same);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddHours(1), entry.UpdatedAt);

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, new TimeEntryValues(new DateOnly(2026, 12, 21), 120, "Taller largo"), Today, Now.AddHours(3), null));
        Assert.Equal("projects.time_entry.future_date", error.Code);
        Assert.Equal(new DateOnly(2026, 12, 19), entry.Date);
        Assert.Equal(2, entry.Version);
    }

    private static TimeEntry LongTimerEntry(Project project)
    {
        var timer = project.StartTimer(Hu1(project), Walter, Now);
        return timer.Stop(Now.AddMinutes(1500), Today);
    }

    [Fact]
    public void EditingATimerEntryOver1440KeepingItsMinutesOnlyChangesTheNote()
    {
        var project = Create();
        var entry = LongTimerEntry(project);

        var changed = project.EditTimeEntry(entry, new TimeEntryValues(Today, 1500, "Taller largo"), Today, Now.AddDays(2), null);

        Assert.Equal([TimeEntryField.Note], changed);
        Assert.Equal(1500, entry.Minutes);
        Assert.Equal("Taller largo", entry.Note);
        Assert.Equal(TimeEntrySource.Timer, entry.Source);
        Assert.Equal(2, entry.Version);
    }

    [Theory]
    [InlineData(true, 1501)]
    [InlineData(false, 1441)]
    [InlineData(false, 0)]
    public void EditingTheMinutesOutsideOneTo1440IsValidationFailedOnMinutes(bool timer, int minutes)
    {
        var project = Create();
        var entry = timer ? LongTimerEntry(project) : project.LogTime(Hu1(project), Walter, new TimeEntryValues(Today, 90, null), Today, Now);
        var before = entry.Minutes;

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, new TimeEntryValues(Today, minutes, null), Today, Now.AddDays(2), null));

        Assert.Equal("validation.failed", error.Code);
        Assert.Equal(["Registra entre 1 y 1440 minutos."], error.FieldErrors["Minutes"]);
        Assert.Equal(before, entry.Minutes);
        Assert.Equal(1, entry.Version);
    }

    [Fact]
    public void ATimerEntryOver1440CanBeBroughtTo1440()
    {
        var project = Create();
        var entry = LongTimerEntry(project);

        var changed = project.EditTimeEntry(entry, new TimeEntryValues(Today, 1440, null), Today, Now.AddDays(2), null);

        Assert.Equal([TimeEntryField.Minutes], changed);
        Assert.Equal(1440, entry.Minutes);
    }

    [Fact]
    public void EveryTimeWriteOnAPausedProjectIs422PausedBeforeTheDateRule()
    {
        var project = Create();
        var entry = project.LogTime(Hu1(project), Walter, new TimeEntryValues(new DateOnly(2026, 12, 19), 90, "Taller"), Today, Now);
        project.Pause(null, Now);

        var log = Assert.Throws<ProjectsDomainException>(
            () => project.LogTime(Hu1(project), Walter, new TimeEntryValues(new DateOnly(2026, 12, 21), 30, null), Today, Now));
        var edit = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, new TimeEntryValues(new DateOnly(2026, 12, 21), 30, null), Today, Now, null));
        var remove = Assert.Throws<ProjectsDomainException>(() => project.RemoveTimeEntry(entry, null));

        Assert.Equal("projects.project.paused", log.Code);
        Assert.Equal("projects.project.paused", edit.Code);
        Assert.Equal("projects.project.paused", remove.Code);
        Assert.Equal(90, entry.Minutes);
        Assert.Equal(1, entry.Version);
    }

    [Fact]
    public void AnEntryOfAnotherProjectIsRejected()
    {
        var project = Create();
        var other = Create("Otro proyecto");
        var foreign = other.LogTime(Hu1(other), Walter, new TimeEntryValues(Today, 30, null), Today, Now);

        Assert.Throws<InvalidOperationException>(() => project.EditTimeEntry(foreign, new TimeEntryValues(Today, 45, null), Today, Now, null));
        Assert.Throws<InvalidOperationException>(() => project.RemoveTimeEntry(foreign, null));
    }
}
