using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Caracterización del detalle de una historia (spec 2026-12-19, deuda 577): qué columnas y qué nombres lleva cada fila de
/// actividad según su clase. Los literales están escritos a mano: no se calculan con el mismo <c>switch</c> que el código.</summary>
public sealed class ProjectStoryDetailComposerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000d2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000d3");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000d4");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private readonly FakeServiceTypeRepository _types = new();

    private ProjectStoryDetailComposer Composer() =>
        new(
            new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work),
            _projects,
            _members,
            _types,
            new FakeProjectStoryTimeProbe());

    private ServiceType StoredType(string name)
    {
        var type = ServiceType.Create(
            Tenant, name, new ServiceVariantSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), name, "SRV-001"), Now);
        _types.Add(type);
        return type;
    }

    // «Talleres» trae tipo en el ítem; «Capacitación» no.
    private Project QuotedProject(Guid workshopsType)
    {
        var scope = new QuotedScope(
            [],
            [
                new QuotedItem(Guid.CreateVersion7(), "Talleres", null, workshopsType, [new QuotedEstimate(Guid.CreateVersion7(), 8m)]),
                new QuotedItem(Guid.CreateVersion7(), "Capacitación", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)]),
            ],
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
        _projects.Add(project);
        return project;
    }

    [Fact]
    public async Task ACompletedQuotedStoryShowsItsServiceType()
    {
        var project = QuotedProject(StoredType("Desarrollo").Id);
        var story = project.Stories.Single(candidate => candidate.Title == "Capacitación");
        var support = StoredType("Soporte");
        project.EditStory(
            story.Id, null, new StoryEdit(story.Title, null, story.EpicId, null, [], support.Id), Lina, Now.AddMinutes(1));

        var result = await Composer().ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Equal(support.Id, result.Story.ServiceTypeId);
        Assert.Equal("Soporte", result.Story.ServiceTypeName);
        Assert.NotNull(result.Story.QuotedItem);
        Assert.Null(result.Story.QuotedItem.ServiceTypeName);
    }

    [Fact]
    public async Task AQuotedStoryWithItsOwnServiceTypeKeepsItInTheQuotedItem()
    {
        var project = QuotedProject(StoredType("Desarrollo").Id);
        var story = project.Stories.Single(candidate => candidate.Title == "Talleres");

        var result = await Composer().ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Null(result.Story.ServiceTypeId);
        Assert.Null(result.Story.ServiceTypeName);
        Assert.Equal("Desarrollo", result.Story.QuotedItem!.ServiceTypeName);
    }

    [Fact]
    public async Task AStoryWithoutServiceTypeStillOpens()
    {
        var project = QuotedProject(StoredType("Desarrollo").Id);
        var story = project.Stories.Single(candidate => candidate.Title == "Capacitación");

        var result = await Composer().ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Null(result.Story.ServiceTypeId);
        Assert.Null(result.Story.ServiceTypeName);
        Assert.Null(result.Story.QuotedItem!.ServiceTypeName);
    }

    [Fact]
    public async Task TheActivityShowsColumnsForAMoveNamesForAnAssignmentAndNothingForCreatedOrEdited()
    {
        _members.Names[Lina] = "Lina Líder";
        _members.Names[Walter] = "Walter Trabajador";
        var scope = new QuotedScope(
            [],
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
        var story = project.Stories[0];
        project.MoveStory(story.Id, StoryColumn.InProgress, false, Lina, Now.AddMinutes(1));
        project.EditStory(
            story.Id,
            Walter,
            new StoryEdit("Capacitación del equipo", null, null, null, []),
            Lina,
            Now.AddMinutes(2));
        _projects.Add(project);
        _projects.Activity.AddRange(project.PullActivity());

        var result = await Composer().ComposeAsync(Tenant, project, story, CancellationToken.None);

        var rows = result.Story.Activity.Select(row => (row.Kind, row.From, row.To)).ToList();
        Assert.Equal(
            [
                ("Edited", (string?)null, (string?)null),
                ("Assigned", null, "Walter Trabajador"),
                ("Moved", "ToDo", "InProgress"),
                ("Created", null, null),
            ],
            rows);
    }

    [Fact]
    public async Task TheStoryOfAPausedProjectOffersNoAction()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            Lina,
            Now);
        var story = project.AddStory("Soporte posterior", null, Guid.CreateVersion7(), Lina, Now);
        _projects.Add(project);
        var composer = new ProjectStoryDetailComposer(
            new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage),
            _projects,
            _members,
            new FakeServiceTypeRepository(),
            new FakeProjectStoryTimeProbe());
        project.Pause(Lina, Now);

        var paused = await composer.ComposeAsync(Tenant, project, story, CancellationToken.None);
        project.Resume(Now);
        var resumed = await composer.ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Empty(paused.Story.AllowedActions);
        Assert.Equal(["MoveStory", "EditStory", "LogTime", "DeleteStory"], resumed.Story.AllowedActions);
    }

    private static Project ProjectWithAddedStory(QuotedScope scope, out ProjectStory story)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            scope,
            Lina,
            Now);
        story = project.AddStory("Soporte posterior", null, Guid.CreateVersion7(), Lina, Now);
        return project;
    }

    private ProjectStoryDetailComposer ComposerWith(FakeProjectStoryTimeProbe probe, params string[] permissions) =>
        new(new FakeExecutionContext(Tenant, permissions), _projects, _members, new FakeServiceTypeRepository(), probe);

    [Fact]
    public async Task TheStoryOfAnActiveProjectHasNoPausedActions()
    {
        var project = ProjectWithAddedStory(new QuotedScope([], [], string.Empty, string.Empty), out var story);
        _projects.Add(project);
        var composer = ComposerWith(
            new FakeProjectStoryTimeProbe(), ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);

        var result = await composer.ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.NotNull(result.Story.PausedActions);
        Assert.Empty(result.Story.PausedActions);
        Assert.Equal(["MoveStory", "EditStory", "LogTime", "DeleteStory"], result.Story.AllowedActions);
    }

    [Fact]
    public async Task TheStoryOfAPausedProjectListsWhatEachCallerCouldDoOnceResumed()
    {
        var project = ProjectWithAddedStory(new QuotedScope([], [], string.Empty, string.Empty), out var story);
        _projects.Add(project);
        project.Pause(Lina, Now);
        var probe = new FakeProjectStoryTimeProbe();

        var manager = await ComposerWith(
            probe, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage)
            .ComposeAsync(Tenant, project, story, CancellationToken.None);
        var onlyManage = await ComposerWith(probe, ProjectsPermissions.Read, ProjectsPermissions.Manage)
            .ComposeAsync(Tenant, project, story, CancellationToken.None);
        var worker = await ComposerWith(probe, ProjectsPermissions.Read, ProjectsPermissions.Work)
            .ComposeAsync(Tenant, project, story, CancellationToken.None);
        var reader = await ComposerWith(probe, ProjectsPermissions.Read)
            .ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Equal(["MoveStory", "EditStory", "LogTime", "DeleteStory"], manager.Story.PausedActions);
        Assert.Equal(["DeleteStory"], onlyManage.Story.PausedActions);
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], worker.Story.PausedActions);
        Assert.Empty(reader.Story.PausedActions);
        Assert.Empty(manager.Story.AllowedActions);
        Assert.Empty(onlyManage.Story.AllowedActions);
        Assert.Empty(worker.Story.AllowedActions);
        Assert.Empty(reader.Story.AllowedActions);
    }

    [Fact]
    public async Task ThePausedStoryOffersNoDeleteWhenItCouldNotBeDeleted()
    {
        var emptyScope = new QuotedScope([], [], string.Empty, string.Empty);
        var withTime = ProjectWithAddedStory(emptyScope, out var storyWithTime);
        _projects.Add(withTime);
        withTime.Pause(Lina, Now);
        var probe = new FakeProjectStoryTimeProbe();
        probe.WithTime.Add(storyWithTime.Id);

        var quotedScope = new QuotedScope(
            [],
            [new QuotedItem(Guid.CreateVersion7(), "Capacitación", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)])],
            string.Empty,
            string.Empty);
        var quoted = ProjectWithAddedStory(quotedScope, out _);
        var quotedStory = quoted.Stories.Single(candidate => !candidate.OutOfScope);
        _projects.Add(quoted);
        quoted.Pause(Lina, Now);

        var composer = ComposerWith(
            probe, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);
        var tracked = await composer.ComposeAsync(Tenant, withTime, storyWithTime, CancellationToken.None);
        var fromScope = await composer.ComposeAsync(Tenant, quoted, quotedStory, CancellationToken.None);

        Assert.Equal(["MoveStory", "EditStory", "LogTime"], tracked.Story.PausedActions);
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], fromScope.Story.PausedActions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTimePortIsAskedAtMostOncePerDetailWhetherActiveOrPaused(bool paused)
    {
        var project = ProjectWithAddedStory(new QuotedScope([], [], string.Empty, string.Empty), out var story);
        _projects.Add(project);
        if (paused)
        {
            project.Pause(Lina, Now);
        }

        var probe = new FakeProjectStoryTimeProbe();
        var composer = ComposerWith(
            probe, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);

        var result = await composer.ComposeAsync(Tenant, project, story, CancellationToken.None);

        Assert.Contains("DeleteStory", paused ? result.Story.PausedActions : result.Story.AllowedActions);
        Assert.Equal(1, probe.Calls);
    }
}
