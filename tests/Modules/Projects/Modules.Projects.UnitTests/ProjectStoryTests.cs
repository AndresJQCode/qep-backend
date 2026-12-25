using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Mover y editar una historia desde el agregado (spec 2026-12-19, rebanada 2): la versión del proyecto sube, la actividad
/// queda pendiente en el agregado y lo que no cambia no deja rastro.</summary>
public sealed class ProjectStoryTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);

    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid WorkshopsItem = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    private static readonly Guid ProcessMapItem = Guid.Parse("01900000-0000-7000-8000-000000000d02");
    private static readonly Guid AppItem = Guid.Parse("01900000-0000-7000-8000-000000000d03");
    private static readonly Guid TrainingItem = Guid.Parse("01900000-0000-7000-8000-000000000d05");
    private static readonly Guid ServiceTypeA = Guid.Parse("01900000-0000-7000-8000-000000000e01");

    private static QuotedItem Item(Guid id, string text, Guid? serviceType) =>
        new(id, text, null, serviceType, [new QuotedEstimate(Developer, 8m)]);

    private static QuotedScope Scope() => new(
        [
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true,
                [Item(WorkshopsItem, "Talleres con el cliente", ServiceTypeA), Item(ProcessMapItem, "Mapa de procesos", ServiceTypeA)]),
            new QuotedPhase(MobilePhase, "App móvil", true, true, [Item(AppItem, "App iOS y Android", null)]),
        ],
        [Item(TrainingItem, "Capacitación", null)],
        "El cliente aporta el contenido.",
        "No incluye hosting.");

    private static Project Create() =>
        Project.CreateFromQuotation(
            TenantId,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            Scope(),
            Walter,
            Now);

    private static Guid FirstStory(Project project) => project.Stories[0].Id;

    private static StoryEdit Edit(
        string title = "Talleres de descubrimiento",
        string? description = null,
        Guid? epicId = null,
        DateOnly? dueDate = null,
        Guid? serviceTypeId = null,
        DateOnly? startDate = null,
        params AcceptanceCriterionInput[] criteria) =>
        new(title, description, epicId, startDate, dueDate, criteria, serviceTypeId);

    private static readonly Guid ServiceTypeB = Guid.Parse("01900000-0000-7000-8000-000000000e02");

    private static ProjectStory StoryOf(Project project, string title) => project.Stories.Single(story => story.Title == title);

    [Theory]
    [InlineData(true, 18, StoryColumn.ToDo, false)]
    [InlineData(true, 19, StoryColumn.ToDo, false)]
    [InlineData(true, 20, StoryColumn.ToDo, true)]
    [InlineData(true, 20, StoryColumn.InProgress, true)]
    [InlineData(true, 20, StoryColumn.InReview, true)]
    [InlineData(true, 20, StoryColumn.Done, false)]
    [InlineData(false, 20, StoryColumn.ToDo, false)]
    public void AStoryIsOverdueOnlyAfterItsDueDateAndUntilDone(bool hasDueDate, int today, StoryColumn column, bool overdue)
    {
        var project = Create();
        var id = FirstStory(project);
        project.EditStory(id, null, Edit(dueDate: hasDueDate ? new DateOnly(2026, 12, 19) : null), Walter, Later);
        project.MoveStory(id, column, false, Walter, Later);

        Assert.Equal(overdue, project.Stories[0].IsOverdue(new DateOnly(2026, 12, today)));
    }

    [Theory]
    [InlineData(480, 480, false)]
    [InlineData(481, 480, true)]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(500, null, false)]
    public void AStoryGoesOverItsEstimateOnlyAboveIt(int logged, int? estimated, bool over)
    {
        Assert.Equal(over, ProjectStory.IsOverEstimate(logged, estimated));
    }

    [Fact]
    public void CreatingFromAQuotationLeavesACreatedActivityPerStory()
    {
        var project = Create();

        var created = project.PullActivity();

        Assert.Equal(4, created.Count);
        Assert.All(created, row =>
        {
            Assert.Equal(StoryActivityKind.Created, row.Kind);
            Assert.Equal(1, row.Ordinal);
            Assert.Equal(StoryColumn.ToDo, row.ToColumn);
            Assert.Null(row.FromColumn);
            Assert.Equal(Walter, row.ActorMemberId);
            Assert.Equal(TenantId, row.TenantId);
            Assert.Equal(project.Id, row.ProjectId);
            Assert.Equal(Now, row.OccurredAt);
        });
        Assert.Equal(project.Stories.Select(story => story.Id), created.Select(row => row.StoryId));
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void MovingToAnyColumnLeavesItThereAndBumpsTheVersion()
    {
        var project = Create();
        project.PullActivity();
        var storyId = FirstStory(project);

        Assert.True(project.MoveStory(storyId, StoryColumn.Done, false, Walter, Later));

        var story = project.Stories[0];
        Assert.Equal(StoryColumn.Done, story.Column);
        Assert.Equal(2, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
        var first = Assert.Single(project.PullActivity());
        Assert.Equal(StoryActivityKind.Moved, first.Kind);
        Assert.Equal(StoryColumn.ToDo, first.FromColumn);
        Assert.Equal(StoryColumn.Done, first.ToColumn);
        Assert.Equal(2, first.Ordinal);
        Assert.Equal(storyId, first.StoryId);
        Assert.Equal(Walter, first.ActorMemberId);

        Assert.True(project.MoveStory(storyId, StoryColumn.InProgress, false, Walter, Later));

        Assert.Equal(StoryColumn.InProgress, story.Column);
        Assert.Equal(3, project.Version);
        var second = Assert.Single(project.PullActivity());
        Assert.Equal(StoryColumn.Done, second.FromColumn);
        Assert.Equal(StoryColumn.InProgress, second.ToColumn);
        Assert.Equal(3, second.Ordinal);
    }

    [Fact]
    public void MovingToTheSameColumnChangesNothing()
    {
        var project = Create();
        project.PullActivity();

        Assert.False(project.MoveStory(FirstStory(project), StoryColumn.ToDo, false, Walter, Later));

        Assert.Equal(1, project.Version);
        Assert.Equal(Now, project.UpdatedAt);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void MovingEditingAndAssigningTouchTheStoryUpdatedAt()
    {
        var project = Create();
        var story = project.Stories[0];
        Assert.Equal(Now, story.UpdatedAt);

        project.MoveStory(story.Id, StoryColumn.InProgress, false, Walter, Later);
        Assert.Equal(Later, story.UpdatedAt);

        var edited = Later.AddHours(1);
        project.EditStory(story.Id, null, Edit(description: "Nueva descripción."), Walter, edited);
        Assert.Equal(edited, story.UpdatedAt);

        var assigned = edited.AddHours(1);
        project.EditStory(story.Id, Walter, Edit(description: "Nueva descripción."), Walter, assigned);
        Assert.Equal(assigned, story.UpdatedAt);
    }

    [Fact]
    public void ChangesThatChangeNothingLeaveTheStoryUpdatedAtAlone()
    {
        var project = Create();
        var story = project.Stories[0];

        project.MoveStory(story.Id, StoryColumn.ToDo, false, Walter, Later);
        project.EditStory(story.Id, null, Edit(title: story.Title, epicId: story.EpicId), Walter, Later);

        Assert.Equal(Now, story.UpdatedAt);
    }

    [Fact]
    public void CompletingTheServiceTypeOfAStoryWithoutOneIsAnEdit()
    {
        var project = Create();
        project.PullActivity();
        var story = StoryOf(project, "Capacitación");

        var changed = project.EditStory(story.Id, null, Edit(title: story.Title, epicId: story.EpicId, serviceTypeId: ServiceTypeB), Walter, Later);

        Assert.Equal([StoryEditField.ServiceType], changed);
        Assert.Equal(ServiceTypeB, story.ServiceTypeId);
        var edited = Assert.Single(project.PullActivity());
        Assert.Equal(StoryActivityKind.Edited, edited.Kind);
        Assert.Equal(2, project.Version);
    }

    [Fact]
    public void AMissingServiceTypeKeepsTheSavedOne()
    {
        var project = Create();
        var story = StoryOf(project, "Talleres con el cliente");

        var changed = project.EditStory(story.Id, null, Edit(title: "Talleres de descubrimiento", epicId: story.EpicId, serviceTypeId: null), Walter, Later);

        Assert.Equal([StoryEditField.Title], changed);
        Assert.Equal(ServiceTypeA, story.ServiceTypeId);
    }

    [Fact]
    public void AnotherServiceTypeOnAQuotedStoryIsFromQuotedScope()
    {
        var project = Create();
        var typed = StoryOf(project, "Talleres con el cliente");
        var completed = StoryOf(project, "Capacitación");
        project.EditStory(completed.Id, null, Edit(title: completed.Title, epicId: completed.EpicId, serviceTypeId: ServiceTypeA), Walter, Later);
        project.PullActivity();
        var version = project.Version;

        foreach (var story in new[] { typed, completed })
        {
            var failure = Assert.Throws<ProjectsDomainException>(
                () => project.EditStory(story.Id, null, Edit(title: "Otro título", epicId: story.EpicId, serviceTypeId: ServiceTypeB), Walter, Later.AddHours(1)));

            Assert.Equal("projects.story.from_quoted_scope", failure.Code);
            Assert.Equal(["ServiceTypeId"], failure.FieldErrors.Keys);
            Assert.NotEqual("Otro título", story.Title);
            Assert.Equal(ServiceTypeA, story.ServiceTypeId);
        }

        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void TheSameServiceTypeOnAQuotedStoryIsNotAChange()
    {
        var project = Create();
        project.PullActivity();
        var story = StoryOf(project, "Talleres con el cliente");

        var changed = project.EditStory(story.Id, null, Edit(title: story.Title, epicId: story.EpicId, serviceTypeId: ServiceTypeA), Walter, Later);

        Assert.Empty(changed);
        Assert.Empty(project.PullActivity());
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void AnAddedStoryCanChangeItsServiceType()
    {
        var project = Create();
        var added = project.AddStory("Integración con la pasarela de pagos", null, ServiceTypeA, Walter, Later);
        project.PullActivity();

        var changed = project.EditStory(added.Id, null, Edit(title: added.Title, epicId: added.EpicId, serviceTypeId: ServiceTypeB), Walter, Later.AddHours(1));

        Assert.Equal([StoryEditField.ServiceType], changed);
        Assert.Equal(ServiceTypeB, added.ServiceTypeId);
    }

    [Fact]
    public void EditingRecordsAssignedThenEditedAndTheChangedFields()
    {
        var project = Create();
        project.PullActivity();
        var epic = project.Epics[1].Id;
        var storyId = FirstStory(project);

        var changed = project.EditStory(
            storyId,
            Walter,
            Edit(
                description: "Como coordinadora quiero agendar los talleres para validar el alcance.",
                epicId: epic,
                dueDate: new DateOnly(2027, 3, 15),
                criteria:
                [
                    new AcceptanceCriterionInput(null, "Agenda enviada al cliente", true),
                    new AcceptanceCriterionInput(null, "Acta firmada", false),
                ]),
            Walter,
            Later);

        Assert.Equal(
            [StoryEditField.Title, StoryEditField.Description, StoryEditField.Assignee, StoryEditField.Epic, StoryEditField.DueDate, StoryEditField.Criteria],
            changed);
        var story = project.Stories[0];
        Assert.Equal("Talleres de descubrimiento", story.Title);
        Assert.Equal("Como coordinadora quiero agendar los talleres para validar el alcance.", story.Description);
        Assert.Equal(Walter, story.AssigneeMemberId);
        Assert.Equal(epic, story.EpicId);
        Assert.Equal(new DateOnly(2027, 3, 15), story.DueDate);
        Assert.Equal(["Agenda enviada al cliente", "Acta firmada"], story.Criteria.Select(criterion => criterion.Text));
        Assert.Equal([true, false], story.Criteria.Select(criterion => criterion.Done));
        Assert.Equal([1, 2], story.Criteria.Select(criterion => criterion.Position));
        Assert.Equal(2, project.Version);
        var rows = project.PullActivity();
        Assert.Equal([StoryActivityKind.Assigned, StoryActivityKind.Edited], rows.Select(row => row.Kind));
        Assert.Equal([2, 3], rows.Select(row => row.Ordinal));
        Assert.Null(rows[0].FromMemberId);
        Assert.Equal(Walter, rows[0].ToMemberId);
        Assert.Null(rows[1].FromColumn);
        Assert.Null(rows[1].ToColumn);
    }

    [Theory]
    [InlineData(20, 19, false)]
    [InlineData(19, 19, true)]
    [InlineData(18, 19, true)]
    [InlineData(20, null, true)]
    [InlineData(null, 19, true)]
    public void AStoryCannotStartAfterItsDueDate(int? start, int? due, bool saved)
    {
        static DateOnly? Day(int? day) => day is { } value ? new DateOnly(2026, 12, value) : null;

        var project = Create();
        var story = project.Stories[0];
        var title = story.Title;
        project.PullActivity();
        var edit = Edit(
            title: "Otro título",
            epicId: story.EpicId,
            startDate: Day(start),
            dueDate: Day(due),
            criteria: [new AcceptanceCriterionInput(null, "Acta firmada", false)]);

        if (saved)
        {
            project.EditStory(story.Id, null, edit, Walter, Later);

            Assert.Equal(Day(start), project.Stories[0].StartDate);
            Assert.Equal(Day(due), project.Stories[0].DueDate);
            return;
        }

        var exception = Assert.Throws<ProjectsDomainException>(() => project.EditStory(story.Id, null, edit, Walter, Later));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["StartDate"], exception.FieldErrors.Keys);
        Assert.Equal(title, project.Stories[0].Title);
        Assert.Null(project.Stories[0].StartDate);
        Assert.Null(project.Stories[0].DueDate);
        Assert.Empty(project.Stories[0].Criteria);
        Assert.Equal(1, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void ChangingOnlyTheStartDateIsAnEdit()
    {
        var project = Create();
        project.PullActivity();
        var story = project.Stories[0];
        var edit = Edit(title: story.Title, epicId: story.EpicId, startDate: new DateOnly(2027, 3, 1));

        var changed = project.EditStory(story.Id, null, edit, Walter, Later);

        Assert.Equal([StoryEditField.StartDate], changed);
        Assert.Equal(new DateOnly(2027, 3, 1), project.Stories[0].StartDate);
        Assert.Equal(2, project.Version);
        Assert.Equal(StoryActivityKind.Edited, Assert.Single(project.PullActivity()).Kind);

        Assert.Empty(project.EditStory(story.Id, null, edit, Walter, Later.AddHours(1)));
        Assert.Equal(2, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void EditingKeepsTheQuotedScopeAndTheSourceItem()
    {
        var project = Create();
        var before = project.QuotedScope;
        var story = project.Stories[0];
        var source = story.SourceItemId;
        var serviceType = story.ServiceTypeId;

        project.EditStory(story.Id, Walter, Edit(description: "Otra"), Walter, Later);

        Assert.Equal(before, project.QuotedScope);
        Assert.Equal(source, story.SourceItemId);
        Assert.Equal(serviceType, story.ServiceTypeId);
    }

    [Fact]
    public void SavingTheSameValuesChangesNothing()
    {
        var project = Create();
        project.PullActivity();
        var story = project.Stories[0];

        var changed = project.EditStory(
            story.Id, null, Edit(title: story.Title, epicId: story.EpicId), Walter, Later);

        Assert.Empty(changed);
        Assert.Equal(1, project.Version);
        Assert.Equal(Now, project.UpdatedAt);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void CriteriaAreReplacedByIdNewOnesAddedAndMissingOnesRemoved()
    {
        var project = Create();
        var story = project.Stories[0];
        project.EditStory(
            story.Id, null,
            Edit(criteria: [new AcceptanceCriterionInput(null, "Primero", false), new AcceptanceCriterionInput(null, "Segundo", false)]),
            Walter, Later);
        var a = story.Criteria[0].Id;
        var b = story.Criteria[1].Id;

        var changed = project.EditStory(
            story.Id, null,
            Edit(criteria: [new AcceptanceCriterionInput(b, "Segundo, ajustado", true), new AcceptanceCriterionInput(null, "Tercero", false)]),
            Walter, Later);

        Assert.Equal([StoryEditField.Criteria], changed);
        Assert.Equal(["Segundo, ajustado", "Tercero"], story.Criteria.Select(criterion => criterion.Text));
        Assert.Equal(b, story.Criteria[0].Id);
        Assert.True(story.Criteria[0].Done);
        Assert.Equal([1, 2], story.Criteria.Select(criterion => criterion.Position));
        Assert.DoesNotContain(story.Criteria, criterion => criterion.Id == a);
    }

    [Fact]
    public void AnUnknownOrRepeatedCriterionIdIsValidationFailed()
    {
        var project = Create();
        var story = project.Stories[0];
        project.EditStory(
            story.Id, null, Edit(criteria: [new AcceptanceCriterionInput(null, "Primero", false)]), Walter, Later);
        var known = story.Criteria[0].Id;

        var unknown = Assert.Throws<ProjectsDomainException>(() => project.EditStory(
            story.Id, null, Edit(criteria: [new AcceptanceCriterionInput(Guid.NewGuid(), "Ajeno", false)]), Walter, Later));
        Assert.Equal("validation.failed", unknown.Code);
        Assert.Contains("Criteria[0].Id", unknown.FieldErrors.Keys);

        var repeated = Assert.Throws<ProjectsDomainException>(() => project.EditStory(
            story.Id,
            null,
            Edit(criteria: [new AcceptanceCriterionInput(known, "Uno", false), new AcceptanceCriterionInput(known, "Dos", false)]),
            Walter,
            Later));
        Assert.Equal("validation.failed", repeated.Code);
        Assert.Contains("Criteria[1].Id", repeated.FieldErrors.Keys);
    }

    [Fact]
    public void AnEpicOfAnotherProjectIsEpicNotFound()
    {
        var project = Create();
        project.PullActivity();

        var failure = Assert.Throws<ProjectsDomainException>(() => project.EditStory(
            FirstStory(project), Walter, Edit(epicId: Guid.NewGuid()), Walter, Later));

        Assert.Equal("projects.story.epic_not_found", failure.Code);
        Assert.Contains("EpicId", failure.FieldErrors.Keys);
        Assert.Equal(1, project.Version);
        Assert.Equal("Talleres con el cliente", project.Stories[0].Title);
        Assert.Null(project.Stories[0].AssigneeMemberId);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void LocateFindsThePhaseItemAndTheLooseOne()
    {
        var scope = Scope();

        var inPhase = scope.Locate(WorkshopsItem);
        var loose = scope.Locate(TrainingItem);

        Assert.NotNull(inPhase);
        Assert.Equal("Talleres con el cliente", inPhase.Item.Text);
        Assert.Equal("Descubrimiento", inPhase.Phase?.Name);
        Assert.NotNull(loose);
        Assert.Equal("Capacitación", loose.Item.Text);
        Assert.Null(loose.Phase);
        Assert.Null(scope.Locate(Guid.NewGuid()));
    }
}
