using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Editar y mover una historia con los puertos como dobles (spec 2026-12-19, deuda 577): lo que la auditoría publica y el
/// orden de los errores (404 antes que 412) no cambian con el cargador ni con el enum de campos.</summary>
public sealed class ProjectStoriesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000e3");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000e4");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeServiceTypeRepository _types = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectStoryTimeProbe _time = new();
    private readonly FakeExecutionContext _context = new(Tenant, ProjectsPermissions.Work);

    private Project StoredProject()
    {
        var scope = new QuotedScope(
            [new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true, [])],
            [new QuotedItem(Guid.CreateVersion7(), "Capacitación", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)])],
            string.Empty,
            string.Empty);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            scope,
            Lina,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private Task<ProjectStoryResult> UpdateTypeAsync(Project project, ProjectStory story, Guid serviceTypeId, string title = "Capacitación") =>
        UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(
                Tenant, project.Id, story.Id, project.Version,
                new UpdateProjectStoryRequest(title, null, null, null, null, [], serviceTypeId)),
            CancellationToken.None);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Un <c>PUT</c> que sólo mueve las fechas; <paramref name="startDate"/> es el JSON de la clave, o <c>null</c> para no mandarla.</summary>
    private Task<ProjectStoryResult> UpdateDatesAsync(Project project, ProjectStory story, string? startDate, DateOnly? dueDate) =>
        UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(
                Tenant, project.Id, story.Id, project.Version,
                new UpdateProjectStoryRequest(story.Title, null, null, null, dueDate, [])
                {
                    StartDate = startDate is null ? default : Json(startDate),
                }),
            CancellationToken.None);

    private void ForgetAuditAndSaves(out int saves)
    {
        _audit.Entries.Clear();
        _audit.ChangedFields.Clear();
        saves = _unitOfWork.Saves;
    }

    private void AssertNothingSavedOrAudited()
    {
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    private ProjectStoryDetailComposer Composer() => new(_context, _projects, _members, _types, _time);

    private UpdateProjectStoryHandler UpdateHandler() =>
        new(
            _context,
            new FakeTenantModules(),
            new FakeClock(Now.AddHours(1)),
            _projects,
            _members,
            _types,
            _unitOfWork,
            _audit,
            new UpdateProjectStoryValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(Lina), _context),
            Composer());

    private MoveProjectStoryHandler MoveHandler() =>
        new(
            _context,
            new FakeTenantModules(),
            new FakeClock(Now.AddHours(1)),
            _projects,
            _unitOfWork,
            _audit,
            new MoveProjectStoryValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(Lina), _context),
            Composer(),
            TestAdvanceReader.Create());

    private static UpdateProjectStoryRequest SameStoryWith(string title, Guid? assignee, IReadOnlyList<AcceptanceCriterionRequest> criteria) =>
        new(title, null, assignee, null, null, criteria);

    [Fact]
    public async Task EditingAuditsTheChangedFieldsWithTheContractNamesInOrder()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        _members.Eligible.Add(new ProjectsMember(Walter, "Walter Trabajador", null));

        await UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(
                Tenant,
                project.Id,
                story.Id,
                project.Version,
                SameStoryWith("Capacitación del equipo", Walter, [new AcceptanceCriterionRequest(null, "Entrega el manual", false)])),
            CancellationToken.None);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("projects.story.updated", entry.Action);
        Assert.Equal(["title", "assigneeMemberId", "criteria"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task EditingEveryFieldAuditsAllEightContractNamesInOrder()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        var otherEpic = Assert.Single(project.Epics).Id;
        _members.Eligible.Add(new ProjectsMember(Walter, "Walter Trabajador", null));

        await UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(
                Tenant,
                project.Id,
                story.Id,
                project.Version,
                new UpdateProjectStoryRequest(
                    "Capacitación del equipo",
                    "Como coordinadora quiero agendar los talleres.",
                    Walter,
                    otherEpic,
                    new DateOnly(2027, 3, 15),
                    [new AcceptanceCriterionRequest(null, "Entrega el manual", false)],
                    _types.Seed(Tenant).Id)
                {
                    StartDate = Json("\"2027-03-01\""),
                }),
            CancellationToken.None);

        Assert.Equal(
            ["title", "description", "assigneeMemberId", "epicId", "startDate", "dueDate", "criteria", "serviceTypeId"],
            Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task AnAbsentStartDateKeepsTheSavedOneAndNullClearsIt()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        await UpdateDatesAsync(project, story, startDate: "\"2027-03-01\"", dueDate: null);
        ForgetAuditAndSaves(out var saves);

        var kept = await UpdateDatesAsync(project, story, startDate: null, dueDate: null);

        Assert.Equal(new DateOnly(2027, 3, 1), kept.Story.StartDate);
        Assert.Empty(_audit.Entries);
        Assert.Equal(saves, _unitOfWork.Saves);

        var cleared = await UpdateDatesAsync(project, story, startDate: "null", dueDate: null);

        Assert.Null(cleared.Story.StartDate);
        Assert.Equal(["startDate"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task ADueDateBeforeTheSavedStartIsMarkedOnStartDate()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        await UpdateDatesAsync(project, story, startDate: "\"2027-03-10\"", dueDate: null);
        ForgetAuditAndSaves(out var saves);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => UpdateDatesAsync(project, story, startDate: null, dueDate: new DateOnly(2027, 3, 9)));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["StartDate"], exception.FieldErrors.Keys);
        Assert.Empty(_audit.Entries);
        Assert.Equal(saves, _unitOfWork.Saves);
        Assert.Null(story.DueDate);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("archived")]
    [InlineData("other-tenant")]
    public async Task AnUnusableServiceTypeIsServiceTypeNotFound(string kind)
    {
        var project = StoredProject();
        var unusable = kind switch
        {
            "archived" => _types.Seed(Tenant, archived: true).Id,
            "other-tenant" => _types.Seed(Guid.CreateVersion7()).Id,
            _ => Guid.CreateVersion7(),
        };

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateTypeAsync(project, project.Stories[0], unusable));

        Assert.Equal("projects.story.service_type_not_found", exception.Code);
        Assert.Equal(["ServiceTypeId"], exception.FieldErrors.Keys);
        AssertNothingSavedOrAudited();
        Assert.Null(project.Stories[0].ServiceTypeId);
    }

    [Fact]
    public async Task AnUnknownServiceTypeOnATypedQuotedStoryIsFromQuotedScope()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        await UpdateTypeAsync(project, story, _types.Seed(Tenant).Id);
        _audit.Entries.Clear();
        _audit.ChangedFields.Clear();
        var saves = _unitOfWork.Saves;

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => UpdateTypeAsync(project, story, Guid.CreateVersion7()));

        Assert.Equal("projects.story.from_quoted_scope", exception.Code);
        Assert.Equal(["ServiceTypeId"], exception.FieldErrors.Keys);
        Assert.Empty(_audit.Entries);
        Assert.Equal(saves, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnArchivedServiceTypeAlreadySavedDoesNotBlockTheEdit()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        var saved = _types.Seed(Tenant);
        await UpdateTypeAsync(project, story, saved.Id);
        saved.Archive(Now);
        _audit.Entries.Clear();
        _audit.ChangedFields.Clear();

        await UpdateTypeAsync(project, story, saved.Id, title: "Capacitación del equipo");

        Assert.Equal(saved.Id, story.ServiceTypeId);
        Assert.Equal(["title"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task AMissingStoryIsNotFoundEvenWithAStaleVersion()
    {
        var project = StoredProject();
        var missing = Guid.CreateVersion7();

        var update = await Assert.ThrowsAsync<ResourceNotFoundException>(() => UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(Tenant, project.Id, missing, 99, SameStoryWith("Capacitación", null, [])),
            CancellationToken.None));
        var move = await Assert.ThrowsAsync<ResourceNotFoundException>(() => MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, missing, 99, new MoveProjectStoryRequest("Done")),
            CancellationToken.None));

        Assert.Equal("projects.story.not_found", update.Code);
        Assert.Equal("projects.story.not_found", move.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AMissingProjectIsNotFoundEvenWithAStaleVersion()
    {
        var update = await Assert.ThrowsAsync<ResourceNotFoundException>(() => UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(Tenant, Guid.CreateVersion7(), Guid.CreateVersion7(), 99, SameStoryWith("Capacitación", null, [])),
            CancellationToken.None));
        var move = await Assert.ThrowsAsync<ResourceNotFoundException>(() => MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, Guid.CreateVersion7(), Guid.CreateVersion7(), 99, new MoveProjectStoryRequest("Done")),
            CancellationToken.None));

        Assert.Equal("projects.project.not_found", update.Code);
        Assert.Equal("projects.project.not_found", move.Code);
    }

    [Fact]
    public async Task AnExistingStoryWithAStaleVersionIsAConcurrencyConflict()
    {
        var project = StoredProject();
        var story = project.Stories[0];

        var update = await Assert.ThrowsAsync<RequestConcurrencyException>(() => UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(Tenant, project.Id, story.Id, 99, SameStoryWith("Capacitación", null, [])),
            CancellationToken.None));
        var move = await Assert.ThrowsAsync<RequestConcurrencyException>(() => MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, story.Id, 99, new MoveProjectStoryRequest("Done")),
            CancellationToken.None));

        Assert.Equal("concurrency.conflict", update.Code);
        Assert.Equal("concurrency.conflict", move.Code);
    }

    [Fact]
    public async Task EditingAStoryOnAPausedProjectIs422PausedBeforeTheAssigneeCheck()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        project.Pause(Lina, Now);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateHandler().HandleAsync(
            new UpdateProjectStoryCommand(
                Tenant, project.Id, story.Id, project.Version, SameStoryWith("Capacitación del equipo", Walter, [])),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", exception.Code);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal("Capacitación", story.Title);
    }

    [Fact]
    public async Task MovingAStoryOnAPausedProjectIs422Paused()
    {
        var project = StoredProject();
        var story = project.Stories[0];
        project.Pause(Lina, Now);

        var toAnother = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, story.Id, project.Version, new MoveProjectStoryRequest("Done")),
            CancellationToken.None));
        var toTheSame = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, story.Id, project.Version, new MoveProjectStoryRequest("ToDo")),
            CancellationToken.None));

        Assert.Equal("projects.project.paused", toAnother.Code);
        Assert.Equal("projects.project.paused", toTheSame.Code);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(StoryColumn.ToDo, story.Column);
    }
}
