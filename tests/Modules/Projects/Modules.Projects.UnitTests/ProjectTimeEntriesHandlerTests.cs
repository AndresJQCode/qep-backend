using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-20 (cronómetro y registro de tiempo), paso 8: listar, registrar, editar y borrar un registro. El dueño, la pausa, la
/// fecha del tenant, la auditoría y <c>canEdit</c>, con los puertos como dobles. La lista se compone con el compositor de verdad.</summary>
public sealed class ProjectTimeEntriesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Ada = Guid.Parse("01900000-0000-7000-8000-0000000000f5");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateOnly Yesterday = new(2026, 12, 19);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectHoursNoticeRepository _notices = new();
    private readonly FakeProjectHoursEventPublisher _events = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    public ProjectTimeEntriesHandlerTests()
    {
        _members.Names[Walter] = "Walter Trabajador";
        _members.Names[Lina] = "Lina Líder";
        _members.Names[Ada] = "Ada Asesora";
    }

    private Project StoredProject(bool paused = false)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [
                        new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)]),
                        new QuotedItem(Guid.CreateVersion7(), "Mapa de procesos", null, null, [new QuotedEstimate(Developer, 8m)]),
                    ]),
                ],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);
        project.PullActivity();
        if (paused)
        {
            project.Pause(null, Now);
        }

        _projects.Add(project);
        return project;
    }

    private TimeEntry StoredEntry(Project project, Guid memberId, int minutes = 90, int storyIndex = 0, DateOnly? date = null)
    {
        // Se crea antes de pausar o sin pausa: un registro viejo de un proyecto que se pausó después.
        var wasPaused = project.Status == ProjectStatus.Paused;
        if (wasPaused)
        {
            project.Resume(Now);
        }

        var entry = project.LogTime(project.Stories[storyIndex].Id, memberId, new TimeEntryValues(date ?? Yesterday, minutes, "Taller"), Today, Now);
        if (wasPaused)
        {
            project.Pause(null, Now);
        }

        _entries.Stored.Add(entry);
        return entry;
    }

    /// <summary>Un registro del cronómetro de 1500 minutos (25 horas) de <paramref name="memberId"/>, fechado <c>Yesterday</c>.</summary>
    private TimeEntry StoredTimerEntry(Project project, Guid memberId)
    {
        var timer = project.StartTimer(project.Stories[0].Id, memberId, Now.AddMinutes(-1500));
        var entry = timer.Stop(Now, Yesterday);
        _entries.Stored.Add(entry);
        return entry;
    }

    private static (FakeExecutionContext Context, ProjectsCaller Caller) Caller(Guid? memberId, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        return (context, new ProjectsCaller(new FakeMembershipDirectory(memberId), context));
    }

    private TimeEntryListComposer Composer(FakeExecutionContext context, ProjectsCaller caller) =>
        new(context, _entries, _members, caller);

    private ProjectHoursWriter Hours() => TestHoursWriter.Create(_unitOfWork, _projects, _entries, _notices, _events);

    private LogTimeEntryHandler LogHandler(DateTimeOffset now, Guid? memberId, params string[] permissions)
    {
        var (context, caller) = Caller(memberId, permissions);
        return new LogTimeEntryHandler(
            context, new FakeTenantModules(), new FakeTenantClock(now), _projects, _entries, Hours(), _audit,
            new TimeEntryWriteValidator(), caller, Composer(context, caller));
    }

    private UpdateTimeEntryHandler UpdateHandler(Guid? memberId, params string[] permissions)
    {
        var (context, caller) = Caller(memberId, permissions);
        return new UpdateTimeEntryHandler(
            context, new FakeTenantModules(), new FakeTenantClock(Now), _projects, _entries, Hours(), _audit,
            new TimeEntryWriteValidator(), caller, Composer(context, caller));
    }

    private DeleteTimeEntryHandler DeleteHandler(Guid? memberId, params string[] permissions)
    {
        var (context, caller) = Caller(memberId, permissions);
        return new DeleteTimeEntryHandler(
            context, new FakeTenantModules(), new FakeClock(Now), _projects, _entries, Hours(), _audit, caller, Composer(context, caller));
    }

    private ListStoryTimeEntriesHandler ListHandler(Guid? memberId, params string[] permissions)
    {
        var (context, caller) = Caller(memberId, permissions);
        return new ListStoryTimeEntriesHandler(context, new FakeTenantModules(), _projects, Composer(context, caller));
    }

    private static string[] Work => [ProjectsPermissions.Read, ProjectsPermissions.Work];

    private static string[] Manage => [ProjectsPermissions.Read, ProjectsPermissions.Manage];

    private void AssertNothingHappened()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task LoggingSavesAuditsAndReturnsTheWholeList()
    {
        var project = StoredProject();

        var list = await LogHandler(Now, Walter, Work).HandleAsync(
            new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(Yesterday, 90, "Taller con el cliente")),
            CancellationToken.None);

        var created = Assert.Single(_entries.Added);
        var item = Assert.Single(list.Items);
        Assert.Equal(
            new TimeEntryDto(created.Id, Walter, "Walter Trabajador", Yesterday, 90, "Taller con el cliente", "Manual", true, true, false), item);
        Assert.Equal(90, list.TotalMinutes);
        Assert.Equal((Tenant, "projects.time_entry.created", "time_entry", created.Id.ToString(), "success"), Assert.Single(_audit.Entries));
        Assert.Equal(["date", "minutes", "note"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, project.Version);
    }

    // El proyecto se cargó activo y otra persona lo cerró antes de guardar: el estado que manda es el releído con la fila retenida.
    [Theory]
    [InlineData("Log")]
    [InlineData("EditMinutes")]
    [InlineData("EditNoteOnly")]
    [InlineData("Delete")]
    public async Task AProjectClosedMeanwhileRejectsTheTimeWriteAndSavesNothing(string write)
    {
        var project = StoredProject();
        var story = project.Stories[0].Id;
        var entry = write == "Log" ? null : StoredEntry(project, Walter);
        _unitOfWork.StatusUnderLock = ProjectStatus.Closed;
        Task Write() => write switch
        {
            "Log" => LogHandler(Now, Walter, Work).HandleAsync(
                new LogTimeEntryCommand(Tenant, project.Id, story, new TimeEntryWriteRequest(Yesterday, 90, "Taller")),
                CancellationToken.None),
            "Delete" => DeleteHandler(Walter, Work).HandleAsync(
                new DeleteTimeEntryCommand(Tenant, project.Id, story, entry!.Id), CancellationToken.None),
            _ => UpdateHandler(Walter, Work).HandleAsync(
                new UpdateTimeEntryCommand(
                    Tenant, project.Id, story, entry!.Id,
                    write == "EditMinutes"
                        ? new TimeEntryWriteRequest(Yesterday, 120, "Taller")
                        : new TimeEntryWriteRequest(Yesterday, 90, "Otra nota")),
                CancellationToken.None),
        };

        var error = await Assert.ThrowsAsync<ResourceConflictException>(Write);

        Assert.Equal("projects.project.finished", error.Code);
        Assert.Equal([project.Id], _unitOfWork.LockedStatuses);
        Assert.Equal((0, 0), (_unitOfWork.Saves, _unitOfWork.Commits));
    }

    [Fact]
    public async Task LoggingWithoutANoteAuditsWithoutTheNoteField()
    {
        var project = StoredProject();

        await LogHandler(Now, Walter, Work).HandleAsync(
            new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(Yesterday, 30, "  ")),
            CancellationToken.None);

        Assert.Equal(["date", "minutes"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task AFutureDateIs422FutureDateWithTheDateField()
    {
        var project = StoredProject();
        var clock = new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);
        var command = (DateOnly date) => new LogTimeEntryCommand(
            Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(date, 30, null));

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => LogHandler(clock, Walter, Work).HandleAsync(command(Today), CancellationToken.None));

        Assert.Equal("projects.time_entry.future_date", error.Code);
        Assert.True(error.FieldErrors.ContainsKey("Date"));
        AssertNothingHappened();
        Assert.Empty(_entries.Added);

        var list = await LogHandler(clock, Walter, Work).HandleAsync(command(Yesterday), CancellationToken.None);
        Assert.Single(list.Items);
    }

    [Fact]
    public async Task InvalidMinutesAreValidationFailedBeforeAnythingIsLoaded()
    {
        var project = StoredProject();

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => LogHandler(Now, Walter, Work).HandleAsync(
                new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(Yesterday, 0, null)),
                CancellationToken.None));

        Assert.Equal("Minutes", Assert.Single(error.Errors).PropertyName);
        AssertNothingHappened();
    }

    [Fact]
    public async Task LoggingWithoutMembershipIs403AndUnknownStoryIs404()
    {
        var project = StoredProject();

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => LogHandler(Now, null, Work).HandleAsync(
                new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(Yesterday, 30, null)),
                CancellationToken.None));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => LogHandler(Now, Walter, Work).HandleAsync(
                new LogTimeEntryCommand(Tenant, project.Id, Guid.CreateVersion7(), new TimeEntryWriteRequest(Yesterday, 30, null)),
                CancellationToken.None));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal("projects.story.not_found", notFound.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task EditingSomeoneElsesEntryWithoutManageIs403NotOwner()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var command = new UpdateTimeEntryCommand(
            Tenant, project.Id, project.Stories[0].Id, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller"));

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => UpdateHandler(Ada, Work).HandleAsync(command, CancellationToken.None));

        Assert.Equal("projects.time_entry.not_owner", error.Code);
        Assert.Equal(90, entry.Minutes);
        AssertNothingHappened();

        var list = await UpdateHandler(null, Manage).HandleAsync(command, CancellationToken.None);

        Assert.Equal(120, Assert.Single(list.Items).Minutes);
        Assert.Equal(120, entry.Minutes);
    }

    [Fact]
    public async Task TheAuthorEditsOnlyWhatChanged()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var story = project.Stories[0].Id;

        var list = await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None);

        Assert.Equal(120, list.TotalMinutes);
        Assert.Equal((Tenant, "projects.time_entry.updated", "time_entry", entry.Id.ToString(), "success"), Assert.Single(_audit.Entries));
        Assert.Equal(["minutes"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);

        await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None);

        Assert.Single(_audit.Entries);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ATimerEntryOver1440EditsOnlyItsNote()
    {
        var project = StoredProject();
        var entry = StoredTimerEntry(project, Walter);

        var list = await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(
                Tenant, project.Id, project.Stories[0].Id, entry.Id, new TimeEntryWriteRequest(Yesterday, 1500, "Taller largo")),
            CancellationToken.None);

        Assert.Equal(1500, Assert.Single(list.Items).Minutes);
        Assert.Equal(1500, list.TotalMinutes);
        Assert.Equal((Tenant, "projects.time_entry.updated", "time_entry", entry.Id.ToString(), "success"), Assert.Single(_audit.Entries));
        Assert.Equal(["note"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ChangingATimerEntryToAnotherValueOver1440IsValidationFailedAfterTheOwnerCheck()
    {
        var project = StoredProject();
        var entry = StoredTimerEntry(project, Walter);
        var command = new UpdateTimeEntryCommand(
            Tenant, project.Id, project.Stories[0].Id, entry.Id, new TimeEntryWriteRequest(Yesterday, 1501, "Taller largo"));

        var notOwner = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => UpdateHandler(Ada, Work).HandleAsync(command, CancellationToken.None));
        var invalid = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => UpdateHandler(Walter, Work).HandleAsync(command, CancellationToken.None));

        Assert.Equal("projects.time_entry.not_owner", notOwner.Code);
        Assert.Equal("validation.failed", invalid.Code);
        Assert.Equal(["Registra entre 1 y 1440 minutos."], invalid.FieldErrors["Minutes"]);
        Assert.Equal(1500, entry.Minutes);
        AssertNothingHappened();
    }

    [Fact]
    public async Task DeletingRemovesAuditsAndReturnsTheRest()
    {
        var project = StoredProject();
        var first = StoredEntry(project, Walter, 90);
        var second = StoredEntry(project, Walter, 30);

        var list = await DeleteHandler(Walter, Work).HandleAsync(
            new DeleteTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, first.Id), CancellationToken.None);

        Assert.Equal([second.Id], list.Items.Select(item => item.Id));
        Assert.Equal(30, list.TotalMinutes);
        Assert.Equal([first], _entries.Removed);
        Assert.Equal((Tenant, "projects.time_entry.deleted", "time_entry", first.Id.ToString(), "success"), Assert.Single(_audit.Entries));
        Assert.Equal(["timeEntry"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task OnAPausedProjectLogEditAndDeleteAre422PausedAfterTheOwnerCheck()
    {
        var project = StoredProject(paused: true);
        var entry = StoredEntry(project, Walter);
        var story = project.Stories[0].Id;
        var body = new TimeEntryWriteRequest(Yesterday, 30, null);

        var log = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => LogHandler(Now, Walter, Work).HandleAsync(new LogTimeEntryCommand(Tenant, project.Id, story, body), CancellationToken.None));
        var edit = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => UpdateHandler(Walter, Work).HandleAsync(new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, body), CancellationToken.None));
        var delete = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => DeleteHandler(Walter, Work).HandleAsync(new DeleteTimeEntryCommand(Tenant, project.Id, story, entry.Id), CancellationToken.None));
        var notOwner = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => UpdateHandler(Ada, Work).HandleAsync(new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, body), CancellationToken.None));

        Assert.All([log, edit, delete], error => Assert.Equal("projects.project.paused", error.Code));
        Assert.Equal("projects.time_entry.not_owner", notOwner.Code);
        Assert.Equal(90, entry.Minutes);
        Assert.Empty(_entries.Removed);
        AssertNothingHappened();
    }

    [Fact]
    public async Task OnAFinishedProjectLogEditAndDeleteAre409AfterTheOwnerCheck()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var story = project.Stories[0].Id;
        project.Cancel("Sin presupuesto", null, Now);

        var notOwner = await Assert.ThrowsAsync<RequestForbiddenException>(() => UpdateHandler(Lina, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 60, null)),
            CancellationToken.None));
        var log = await Assert.ThrowsAsync<ResourceConflictException>(() => LogHandler(Now, Walter, Work).HandleAsync(
            new LogTimeEntryCommand(Tenant, project.Id, story, new TimeEntryWriteRequest(Yesterday, 60, null)), CancellationToken.None));
        var edit = await Assert.ThrowsAsync<ResourceConflictException>(() => UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 60, null)),
            CancellationToken.None));
        var delete = await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteHandler(Walter, Work).HandleAsync(
            new DeleteTimeEntryCommand(Tenant, project.Id, story, entry.Id), CancellationToken.None));

        Assert.Equal("projects.time_entry.not_owner", notOwner.Code);
        Assert.All([log, edit, delete], error => Assert.Equal("projects.project.finished", error.Code));
        Assert.Equal([entry], _entries.Stored);
        Assert.Equal(90, entry.Minutes);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AnEntryOfAnotherStoryIs404()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter, storyIndex: 1);
        var story = project.Stories[0].Id;
        var body = new TimeEntryWriteRequest(Yesterday, 30, null);

        var edit = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => UpdateHandler(Walter, Work).HandleAsync(new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, body), CancellationToken.None));
        var delete = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => DeleteHandler(Walter, Work).HandleAsync(new DeleteTimeEntryCommand(Tenant, project.Id, story, Guid.CreateVersion7()), CancellationToken.None));

        Assert.Equal("projects.time_entry.not_found", edit.Code);
        Assert.Equal("projects.time_entry.not_found", delete.Code);
        AssertNothingHappened();
    }

    [Fact]
    public async Task CanEditFollowsAuthorManageAndState()
    {
        var project = StoredProject();
        StoredEntry(project, Walter, 90, date: Yesterday);
        StoredEntry(project, Lina, 30, date: Today);
        var query = new ListStoryTimeEntriesQuery(Tenant, project.Id, project.Stories[0].Id);

        async Task<List<bool>> CanEditAsync(Guid? memberId, params string[] permissions) =>
            (await ListHandler(memberId, permissions).HandleAsync(query, CancellationToken.None)).Items
                .OrderBy(item => item.MemberId == Walter ? 0 : 1)
                .Select(item => item.CanEdit)
                .ToList();

        Assert.Equal([true, false], await CanEditAsync(Walter, Work));
        Assert.Equal([true, true], await CanEditAsync(null, Manage));
        Assert.Equal([false, false], await CanEditAsync(Walter, ProjectsPermissions.Read));

        project.Pause(null, Now);
        Assert.Equal([false, false], await CanEditAsync(null, Manage));

        project.Cancel("Sin presupuesto", null, Now);
        Assert.Equal([false, false], await CanEditAsync(null, Manage));
    }

    [Fact]
    public async Task TheListIsNewestFirstWithResolvedNamesAndSources()
    {
        var project = StoredProject();
        StoredEntry(project, Walter, 90, date: Yesterday);
        StoredEntry(project, Lina, 30, date: Today);

        var list = await ListHandler(Walter, Work).HandleAsync(
            new ListStoryTimeEntriesQuery(Tenant, project.Id, project.Stories[0].Id), CancellationToken.None);

        Assert.Equal(["Lina Líder", "Walter Trabajador"], list.Items.Select(item => item.MemberName));
        Assert.Equal(120, list.TotalMinutes);
    }

    [Fact]
    public async Task WithoutWorkOrManageEditIsForbidden()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var body = new TimeEntryWriteRequest(Yesterday, 30, null);

        var edit = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => UpdateHandler(Walter, ProjectsPermissions.Read).HandleAsync(
                new UpdateTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, entry.Id, body), CancellationToken.None));
        var log = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => LogHandler(Now, Walter, ProjectsPermissions.Read).HandleAsync(
                new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, body), CancellationToken.None));
        var list = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ListHandler(Walter, ProjectsPermissions.Work).HandleAsync(
                new ListStoryTimeEntriesQuery(Tenant, project.Id, project.Stories[0].Id), CancellationToken.None));

        Assert.All([edit, log, list], error => Assert.Equal("authorization.denied", error.Code));
        AssertNothingHappened();
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Confirmed)]
    [InlineData(ProjectChargeStatus.Invoiced)]
    [InlineData(ProjectChargeStatus.Paid)]
    public async Task ABilledEntryIsNeitherEditedNorDeletedAndTheListSaysSo(ProjectChargeStatus status)
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var open = StoredEntry(project, Walter, minutes: 30);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(entry, charge);
        _entries.ChargeStatuses[charge] = status;
        var story = project.Stories[0].Id;

        var edit = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None));
        var delete = await Assert.ThrowsAsync<ProjectsDomainException>(() => DeleteHandler(Walter, Work).HandleAsync(
            new DeleteTimeEntryCommand(Tenant, project.Id, story, entry.Id), CancellationToken.None));
        var list = await ListHandler(Walter, Work).HandleAsync(new ListStoryTimeEntriesQuery(Tenant, project.Id, story), CancellationToken.None);

        Assert.Equal("projects.time_entry.billed", edit.Code);
        Assert.Equal("projects.time_entry.billed", delete.Code);
        Assert.Equal(90, entry.Minutes);
        AssertNothingHappened();
        var billed = list.Items.Single(item => item.Id == entry.Id);
        var free = list.Items.Single(item => item.Id == open.Id);
        Assert.True(billed.Billed);
        Assert.False(billed.CanEdit);
        Assert.False(free.Billed);
        Assert.True(free.Billable);
    }

    [Fact]
    public async Task AnEntryInADraftIsStillEditableAndTheOrderOfErrorsPutsPausedFirst()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(entry, charge);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Paid;
        var story = project.Stories[0].Id;
        project.Pause(null, Now);

        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", paused.Code);

        project.Resume(Now);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Draft;
        var list = await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None);

        Assert.Equal(120, Assert.Single(list.Items).Minutes);
        Assert.False(list.Items[0].Billed);
    }

    [Fact]
    public async Task ABilledEntryOfSomeoneElseIsNotEditedNorDeletedEvenWithManage()
    {
        // A-3: «tampoco con projects.manage». El registro es de Walter y quien llama gestiona proyectos sin ser el autor.
        var project = StoredProject();
        var entry = StoredEntry(project, Walter);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(entry, charge);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Confirmed;
        var story = project.Stories[0].Id;

        var edit = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateHandler(null, Manage).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, story, entry.Id, new TimeEntryWriteRequest(Yesterday, 120, "Taller")),
            CancellationToken.None));
        var delete = await Assert.ThrowsAsync<ProjectsDomainException>(() => DeleteHandler(null, Manage).HandleAsync(
            new DeleteTimeEntryCommand(Tenant, project.Id, story, entry.Id), CancellationToken.None));
        var list = await ListHandler(null, Manage).HandleAsync(new ListStoryTimeEntriesQuery(Tenant, project.Id, story), CancellationToken.None);

        Assert.Equal("projects.time_entry.billed", edit.Code);
        Assert.Equal("projects.time_entry.billed", delete.Code);
        Assert.Equal(90, entry.Minutes);
        AssertNothingHappened();
        var item = Assert.Single(list.Items);
        Assert.True(item.Billed);
        Assert.False(item.CanEdit);
    }

    // Consumo de horas (tarjeta 790). El proyecto de estas pruebas estima 960 minutos: el 75 % son 720.
    [Fact]
    public async Task LoggingTimeThatCrossesAThresholdNotifies()
    {
        var project = StoredProject();

        await LogHandler(Now, Walter, Work).HandleAsync(
            new LogTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, new TimeEntryWriteRequest(Yesterday, 720, null)),
            CancellationToken.None);

        var published = Assert.Single(_events.Events);
        Assert.Equal((project.Id, HoursStatus.AtRisk, 720, 960), (published.ProjectId, published.Status, published.LoggedMinutes, published.EstimatedMinutes));
    }

    [Fact]
    public async Task EditingTheMinutesUpNotifies()
    {
        var project = StoredProject();
        var entry = StoredEntry(project, Walter, 600);

        await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, entry.Id, new TimeEntryWriteRequest(Yesterday, 720, "Taller")),
            CancellationToken.None);

        var published = Assert.Single(_events.Events);
        Assert.Equal((HoursStatus.AtRisk, 720), (published.Status, published.LoggedMinutes));
    }

    [Fact]
    public async Task EditingOnlyTheNoteNotifiesNothing()
    {
        var project = StoredProject();
        // Ya llegó al 75 % y no hay aviso guardado: un cambio de minutos sí avisaría.
        var entry = StoredEntry(project, Walter, 720);

        var list = await UpdateHandler(Walter, Work).HandleAsync(
            new UpdateTimeEntryCommand(Tenant, project.Id, project.Stories[0].Id, entry.Id, new TimeEntryWriteRequest(Yesterday, 720, "Otra nota")),
            CancellationToken.None);

        Assert.Equal("Otra nota", Assert.Single(list.Items).Note);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task DeletingAnEntryLowersTheLevel()
    {
        var project = StoredProject();
        var story = project.Stories[0].Id;
        var command = new LogTimeEntryCommand(Tenant, project.Id, story, new TimeEntryWriteRequest(Yesterday, 720, null));
        await LogHandler(Now, Walter, Work).HandleAsync(command, CancellationToken.None);

        await DeleteHandler(Walter, Work).HandleAsync(
            new DeleteTimeEntryCommand(Tenant, project.Id, story, Assert.Single(_entries.Stored).Id), CancellationToken.None);

        Assert.Equal(HoursStatus.OnTrack, Assert.Single(_notices.Stored).Level);
        Assert.Single(_events.Events);

        // Cruzar de nuevo vuelve a avisar.
        await LogHandler(Now, Walter, Work).HandleAsync(command, CancellationToken.None);

        Assert.Equal([1, 2], _events.Events.Select(published => published.Notice));
    }
}
