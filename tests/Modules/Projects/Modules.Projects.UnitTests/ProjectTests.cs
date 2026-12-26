using System.Text.Json;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ProjectTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly Guid WorkshopsItem = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    private static readonly Guid ProcessMapItem = Guid.Parse("01900000-0000-7000-8000-000000000d02");
    private static readonly Guid AppItem = Guid.Parse("01900000-0000-7000-8000-000000000d03");
    private static readonly Guid ConnectorItem = Guid.Parse("01900000-0000-7000-8000-000000000d04");
    private static readonly Guid TrainingItem = Guid.Parse("01900000-0000-7000-8000-000000000d05");
    private static readonly Guid ServiceTypeA = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly Guid ServiceTypeB = Guid.Parse("01900000-0000-7000-8000-000000000e02");

    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid CustomerId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private static QuotedItem Item(Guid id, string text, Guid? serviceType) =>
        new(id, text, null, serviceType, [new QuotedEstimate(Developer, 8m)]);

    private static QuotedScope Scope() => new(
        [
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true,
                [Item(WorkshopsItem, "Talleres con el cliente", ServiceTypeA), Item(ProcessMapItem, "Mapa de procesos", ServiceTypeA)]),
            new QuotedPhase(MobilePhase, "App móvil", true, true, [Item(AppItem, "App iOS y Android", ServiceTypeB)]),
            new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item(ConnectorItem, "Conector con el ERP", ServiceTypeB)]),
        ],
        [Item(TrainingItem, "Capacitación", null)],
        "El cliente aporta el contenido.",
        "No incluye hosting.");

    private static ProjectQuotationOrigin Origin() => new(QuotationId, "COT-0001", CustomerId, "Verde Esencial S.A.S.");

    private static Project Create(string name = "Portal de pacientes", QuotedScope? scope = null) =>
        Project.CreateFromQuotation(TenantId, name, Responsible, Origin(), scope ?? Scope(), Responsible, Now);

    [Fact]
    public void ANewProjectHasNoStoriesDoneAndCountsAllItsStories()
    {
        var scope = new QuotedScope(
            [
                new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item(WorkshopsItem, "Talleres con el cliente", ServiceTypeA)]),
                new QuotedPhase(MobilePhase, "App móvil", true, true, [Item(AppItem, "App iOS y Android", ServiceTypeB)]),
            ],
            [Item(TrainingItem, "Capacitación", null)],
            string.Empty,
            string.Empty);

        var project = Create(scope: scope);

        Assert.Equal(0, project.StoriesDone);
        Assert.Equal(3, project.Stories.Count);
    }

    [Fact]
    public void CreatingFromAQuotationMakesAnEpicPerIncludedPhaseAndAStoryPerItem()
    {
        var project = Create();

        Assert.Equal(["Descubrimiento", "App móvil"], project.Epics.Select(epic => epic.Name));
        Assert.Equal([1, 2], project.Epics.Select(epic => epic.Position));
        Assert.Equal([DiscoveryPhase, MobilePhase], project.Epics.Select(epic => epic.SourcePhaseId));

        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4"], project.Stories.Select(story => story.Key));
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos", "App iOS y Android", "Capacitación"],
            project.Stories.Select(story => story.Title));
        var discovery = project.Epics[0].Id;
        var mobile = project.Epics[1].Id;
        Assert.Equal([discovery, discovery, mobile, (Guid?)null], project.Stories.Select(story => story.EpicId));
        Assert.All(project.Stories, story =>
        {
            Assert.Equal(StoryColumn.ToDo, story.Column);
            Assert.Null(story.AssigneeMemberId);
            Assert.False(story.OutOfScope);
        });
        Assert.Equal([WorkshopsItem, ProcessMapItem, AppItem, TrainingItem], project.Stories.Select(story => story.SourceItemId));
        Assert.Equal([ServiceTypeA, ServiceTypeA, ServiceTypeB, (Guid?)null], project.Stories.Select(story => story.ServiceTypeId));
        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Equal(1, project.Version);
        Assert.Equal(0, project.OutOfScopeCount);
        Assert.Equal(QuotationId, project.QuotationId);
        Assert.Equal("COT-0001", project.QuotationNumber);
        Assert.Equal(CustomerId, project.CustomerId);
        Assert.Equal("Verde Esencial S.A.S.", project.CustomerName);
        Assert.Equal(Responsible, project.ResponsibleMemberId);
    }

    [Fact]
    public void AnOptionalPhaseNotAcceptedMakesNoEpicButStaysInTheQuotedScope()
    {
        var project = Create();

        Assert.DoesNotContain(project.Epics, epic => epic.Name == "Integraciones");
        Assert.DoesNotContain(project.Stories, story => story.Title == "Conector con el ERP");
        Assert.NotNull(project.QuotedScope);
        Assert.Equal(["Integraciones"], project.QuotedScope!.ExcludedOptionalPhases.Select(phase => phase.Name));
        var kept = Assert.Single(project.QuotedScope.Phases, phase => phase.Name == "Integraciones");
        Assert.False(kept.Accepted);
    }

    [Fact]
    public void TheNameIsTrimmedAndMustFit()
    {
        Assert.Equal("Portal", Create("  Portal  ").Name);
        Assert.Throws<ArgumentException>(() => Create(string.Empty));
        Assert.Throws<ArgumentException>(() => Create(new string('a', 201)));
        Assert.Equal(200, Create(new string('a', 200)).Name.Length);
    }

    [Fact]
    public void TheQuotedScopeRoundTripsThroughJsonAndComparesByContent()
    {
        var original = Scope();

        var json = JsonSerializer.Serialize(original, QuotedScope.JsonOptions);
        var restored = JsonSerializer.Deserialize<QuotedScope>(json, QuotedScope.JsonOptions);

        Assert.Equal(original, restored);
        Assert.Equal(Scope(), Scope());
        Assert.NotEqual(original, original with { Exclusions = "Otra cosa." });
    }

    [Fact]
    public void AStoryFromAnItemIsEstimatedWithAllItsRoles()
    {
        var designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
        var scope = new QuotedScope(
            [],
            [new QuotedItem(TrainingItem, "Capacitación", null, null, [new QuotedEstimate(Developer, 1.25m), new QuotedEstimate(designer, 0.5m)])],
            string.Empty,
            string.Empty);

        var project = Create(scope: scope);

        Assert.Equal(105, project.EstimatedMinutesOf(Assert.Single(project.Stories)));
    }

    [Fact]
    public void AnAddedStoryHasNoEstimate()
    {
        var quoted = Create();
        var blank = Project.CreateBlank(TenantId, "Interno", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

        var onQuoted = quoted.AddStory("Ajuste", null, ServiceTypeA, Responsible, Now);
        var onBlank = blank.AddStory("Ajuste", null, ServiceTypeA, Responsible, Now);

        Assert.Null(quoted.EstimatedMinutesOf(onQuoted));
        Assert.Null(blank.EstimatedMinutesOf(onBlank));
    }

    // CA-2 (tarjeta 779): un ítem da una sola historia, así que su estimado no se reparte ni se cuenta dos veces. Si una tarjeta permite
    // partir una historia, esta prueba falla y obliga a decidir el reparto.
    [Fact]
    public void EachQuotedItemGivesItsEstimateToASingleStory()
    {
        var project = Create();

        Assert.Equal(4, project.Stories.Select(story => story.SourceItemId).OfType<Guid>().Distinct().Count());
        Assert.Equal(1920, project.Stories.Sum(project.EstimatedMinutesOf));

        project.AddOptionalPhase(IntegrationsPhase, Responsible, Now);
        project.AddStory("Ajuste", null, ServiceTypeA, Responsible, Now);

        var sources = project.Stories.Select(story => story.SourceItemId).OfType<Guid>().ToList();
        Assert.Equal(5, sources.Count);
        Assert.Equal(5, sources.Distinct().Count());
        Assert.Equal(2400, project.Stories.Sum(project.EstimatedMinutesOf));
    }

    private static bool HasLoneSurrogate(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(text[index]))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void AnEpicNameAndAStoryTitleThatAreTrimmedNeverLeaveASplitEmoji()
    {
        // El emoji ocupa los índices 199 y 200 del nombre y 1999 y 2000 del título: un corte seco en el tope parte el par sustituto.
        var phaseName = new string('a', ProjectEpic.NameMaxLength - 1) + "😀b";
        var itemText = new string('a', ProjectStory.TitleMaxLength - 1) + "😀b";
        var scope = new QuotedScope(
            [new QuotedPhase(DiscoveryPhase, phaseName, false, true, [Item(WorkshopsItem, itemText, ServiceTypeA)])],
            [],
            string.Empty,
            string.Empty);

        var project = Create(scope: scope);

        var name = Assert.Single(project.Epics).Name;
        var title = Assert.Single(project.Stories).Title;
        Assert.False(HasLoneSurrogate(name));
        Assert.False(HasLoneSurrogate(title));
        Assert.True(name.Length <= ProjectEpic.NameMaxLength);
        Assert.True(title.Length <= ProjectStory.TitleMaxLength);
    }

    [Fact]
    public void CreatingABlankProjectHasNoQuotationEpicsNorStories()
    {
        var project = Project.CreateBlank(TenantId, "  Mantenimiento del portal  ", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

        Assert.Equal("Mantenimiento del portal", project.Name);
        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Equal(1, project.Version);
        Assert.Equal(TenantId, project.TenantId);
        Assert.Equal(Responsible, project.ResponsibleMemberId);
        Assert.Equal(CustomerId, project.CustomerId);
        Assert.Equal("Verde Esencial S.A.S.", project.CustomerName);
        Assert.Null(project.QuotationId);
        Assert.Null(project.QuotationNumber);
        Assert.Null(project.QuotedScope);
        Assert.Empty(project.Epics);
        Assert.Empty(project.Stories);
        Assert.Equal(0, project.LastStoryNumber);
        Assert.Equal(0, project.OutOfScopeCount);
        Assert.Equal(0, project.StoriesDone);
        Assert.Empty(project.PullActivity());
        Assert.Equal(Now, project.CreatedAt);
        Assert.Equal(Now, project.UpdatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankProjectNeedsAName(string name) =>
        Assert.Throws<ArgumentException>(() => Project.CreateBlank(TenantId, name, Responsible, CustomerId, "Verde Esencial S.A.S.", Now));

    [Fact]
    public void ABlankProjectNameOf201CharactersIsRefusedAndOneOf200Passes()
    {
        Assert.Throws<ArgumentException>(
            () => Project.CreateBlank(TenantId, new string('a', 201), Responsible, CustomerId, "Verde Esencial S.A.S.", Now));
        Assert.Equal(200, Project.CreateBlank(TenantId, new string('a', 200), Responsible, CustomerId, "Verde Esencial S.A.S.", Now).Name.Length);
    }

    [Fact]
    public void ABlankProjectNeedsACustomerAndKeepsTheFirst200CharactersOfItsName()
    {
        Assert.Throws<ArgumentException>(
            () => Project.CreateBlank(TenantId, "Mantenimiento del portal", Responsible, Guid.Empty, "Verde Esencial S.A.S.", Now));

        var project = Project.CreateBlank(TenantId, "Mantenimiento del portal", Responsible, CustomerId, new string('c', 250), Now);

        Assert.Equal(200, project.CustomerName.Length);
    }

    [Fact]
    public void TheFirstStoryOfABlankProjectIsHU1WithoutMarkAndKeepsItsServiceType()
    {
        var project = Project.CreateBlank(TenantId, "Mantenimiento del portal", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

        var story = project.AddStory("Ajustar el formulario de citas", null, ServiceTypeA, Responsible, Now);

        Assert.Equal("HU-1", story.Key);
        Assert.False(story.OutOfScope);
        Assert.Equal(ServiceTypeA, story.ServiceTypeId);
        Assert.Equal(2, project.Version);
    }

    [Fact]
    public void AcceptingAnOptionalPhaseReturnsANewScopeWithOnlyThatPhaseChanged()
    {
        var original = Scope();

        var accepted = original.WithOptionalPhaseAccepted(IntegrationsPhase);

        Assert.NotSame(original, accepted);
        var integrations = Assert.Single(accepted.Phases, phase => phase.Name == "Integraciones");
        Assert.True(integrations.Accepted);
        Assert.True(integrations.Optional);
        Assert.Equal(original.Phases[0], accepted.Phases[0]);
        Assert.Equal(original.Phases[1], accepted.Phases[1]);
        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], accepted.Phases.Select(phase => phase.Name));
        Assert.Equal(original.Phases[2].Items, integrations.Items);
        Assert.Equal(8m, integrations.Items[0].Estimates[0].Hours);
        Assert.Equal(original.Items, accepted.Items);
        Assert.Equal("El cliente aporta el contenido.", accepted.Assumptions);
        Assert.Equal("No incluye hosting.", accepted.Exclusions);
        Assert.False(original.Phases[2].Accepted);
        Assert.Empty(accepted.ExcludedOptionalPhases);
    }

    [Fact]
    public void AcceptingAMandatoryUnknownOrAcceptedPhaseIsABug()
    {
        var scope = Scope();

        Assert.Throws<InvalidOperationException>(() => scope.WithOptionalPhaseAccepted(DiscoveryPhase));
        Assert.Throws<InvalidOperationException>(() => scope.WithOptionalPhaseAccepted(Guid.Parse("01900000-0000-7000-8000-000000000cff")));
        Assert.Throws<InvalidOperationException>(() => scope.WithOptionalPhaseAccepted(MobilePhase));
    }

    [Fact]
    public void FindPhaseReturnsThePhaseOrNull()
    {
        var scope = Scope();

        Assert.Equal("Integraciones", scope.FindPhase(IntegrationsPhase)?.Name);
        Assert.Null(scope.FindPhase(ConnectorItem));
    }

    [Fact]
    public void TheAvailableOptionalPhasesAreTheOnesNotYetInTheProject()
    {
        var project = Create();
        var blank = Project.CreateBlank(TenantId, "Mantenimiento del portal", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

        Assert.Equal(["Integraciones"], project.AvailableOptionalPhases.Select(phase => phase.Name));
        Assert.Empty(blank.AvailableOptionalPhases);
    }

    private static Project CreateWithCleanActivity()
    {
        var project = Create();
        project.PullActivity();
        return project;
    }

    [Fact]
    public void AddingAnOptionalPhaseAppendsItsEpicAndStoriesWithTheNextKeys()
    {
        var project = CreateWithCleanActivity();
        var later = Now.AddDays(3);

        var epic = project.AddOptionalPhase(IntegrationsPhase, Responsible, later);

        Assert.Equal(["Descubrimiento", "App móvil", "Integraciones"], project.Epics.Select(candidate => candidate.Name));
        Assert.Equal([1, 2, 3], project.Epics.Select(candidate => candidate.Position));
        Assert.Equal(IntegrationsPhase, project.Epics[2].SourcePhaseId);
        Assert.Same(project.Epics[2], epic);
        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4", "HU-5"], project.Stories.Select(story => story.Key));
        var added = project.Stories[4];
        Assert.Equal("Conector con el ERP", added.Title);
        Assert.Equal(epic.Id, added.EpicId);
        Assert.Equal(StoryColumn.ToDo, added.Column);
        Assert.False(added.OutOfScope);
        Assert.Equal(ConnectorItem, added.SourceItemId);
        Assert.Equal(ServiceTypeB, added.ServiceTypeId);
        Assert.Null(added.AssigneeMemberId);
        Assert.Equal(0, project.OutOfScopeCount);
        Assert.Equal(5, project.LastStoryNumber);
        Assert.Equal(2, project.Version);
        Assert.Equal(later, project.UpdatedAt);
        var activity = Assert.Single(project.PullActivity());
        Assert.Equal(StoryActivityKind.Created, activity.Kind);
        Assert.Equal(added.Id, activity.StoryId);
        Assert.Equal(Responsible, activity.ActorMemberId);
        Assert.True(project.QuotedScope!.FindPhase(IntegrationsPhase)!.Accepted);
        Assert.Empty(project.AvailableOptionalPhases);
    }

    [Fact]
    public void AnOptionalPhaseGoesAfterAnEpicCreatedInTheProjectAndSkipsGivenKeys()
    {
        var project = CreateWithCleanActivity();
        project.AddEpic("Soporte posterior", Now);
        var extra = project.AddStory("Ajuste menor", null, ServiceTypeA, Responsible, Now);
        Assert.Equal("HU-5", extra.Key);
        project.RemoveStory(extra.Id, false, Now);

        project.AddOptionalPhase(IntegrationsPhase, Responsible, Now.AddDays(1));

        Assert.Equal(4, project.Epics.Single(epic => epic.SourcePhaseId == IntegrationsPhase).Position);
        Assert.Equal("HU-6", project.Stories[^1].Key);
        Assert.Equal("Conector con el ERP", project.Stories[^1].Title);
    }

    [Fact]
    public void AnActorlessAdditionLeavesTheActivityWithoutActor()
    {
        var project = CreateWithCleanActivity();

        project.AddOptionalPhase(IntegrationsPhase, null, Now.AddDays(1));

        var activity = Assert.Single(project.PullActivity());
        Assert.Null(activity.ActorMemberId);
    }

    [Fact]
    public void AMandatoryOrUnknownPhaseOrABlankProjectIsNotOptional()
    {
        var project = CreateWithCleanActivity();
        var blank = Project.CreateBlank(TenantId, "Mantenimiento del portal", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);

        foreach (var phaseId in new[] { DiscoveryPhase, Guid.Parse("01900000-0000-7000-8000-000000000cff"), ConnectorItem })
        {
            var exception = Assert.Throws<ProjectsDomainException>(() => project.AddOptionalPhase(phaseId, Responsible, Now.AddDays(1)));
            Assert.Equal("projects.project.phase_not_optional", exception.Code);
        }

        var inBlank = Assert.Throws<ProjectsDomainException>(() => blank.AddOptionalPhase(IntegrationsPhase, Responsible, Now.AddDays(1)));
        Assert.Equal("projects.project.phase_not_optional", inBlank.Code);
        Assert.Equal(["Descubrimiento", "App móvil"], project.Epics.Select(epic => epic.Name));
        Assert.Equal(4, project.Stories.Count);
        Assert.Equal(1, project.Version);
        Assert.Empty(project.PullActivity());
        Assert.Empty(blank.Epics);
        Assert.Equal(1, blank.Version);
    }

    [Fact]
    public void AnAlreadyAcceptedPhaseIsABugInTheAggregate()
    {
        var project = CreateWithCleanActivity();

        Assert.Throws<InvalidOperationException>(() => project.AddOptionalPhase(MobilePhase, Responsible, Now.AddDays(1)));
    }

    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a9");

    [Fact]
    public void PausingAnActiveProjectRecordsWhenAndWhoAndBumpsTheVersion()
    {
        var project = CreateWithCleanActivity();
        var later = Now.AddDays(1);
        var epics = project.Epics.Select(epic => epic.Name).ToArray();
        var stories = project.Stories.Select(story => (story.Key, story.Title, story.Column)).ToArray();

        project.Pause(Lina, later);

        Assert.Equal(ProjectStatus.Paused, project.Status);
        Assert.Equal(later, project.PausedAt);
        Assert.Equal(Lina, project.PausedByMemberId);
        Assert.Equal(2, project.Version);
        Assert.Equal(later, project.UpdatedAt);
        Assert.Equal(epics, project.Epics.Select(epic => epic.Name));
        Assert.Equal(stories, project.Stories.Select(story => (story.Key, story.Title, story.Column)));
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void APauseWithoutActorLeavesNoPauser()
    {
        var project = CreateWithCleanActivity();
        var later = Now.AddDays(1);

        project.Pause(null, later);

        Assert.Equal(ProjectStatus.Paused, project.Status);
        Assert.Equal(later, project.PausedAt);
        Assert.Null(project.PausedByMemberId);
    }

    [Fact]
    public void PausingAPausedProjectIs422AlreadyPaused()
    {
        var project = CreateWithCleanActivity();
        var later = Now.AddDays(1);
        project.Pause(Lina, later);

        var exception = Assert.Throws<ProjectsDomainException>(() => project.Pause(Responsible, later.AddHours(2)));

        Assert.Equal("projects.project.already_paused", exception.Code);
        Assert.Equal(2, project.Version);
        Assert.Equal(later, project.PausedAt);
        Assert.Equal(Lina, project.PausedByMemberId);
    }

    [Fact]
    public void ResumingClearsThePauseAndBumpsTheVersion()
    {
        var project = CreateWithCleanActivity();
        var later = Now.AddDays(1);
        project.Pause(Lina, later);

        project.Resume(later.AddHours(1));

        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Null(project.PausedAt);
        Assert.Null(project.PausedByMemberId);
        Assert.Equal(3, project.Version);
    }

    [Fact]
    public void ResumingAnActiveProjectIs422NotPaused()
    {
        var project = CreateWithCleanActivity();

        var exception = Assert.Throws<ProjectsDomainException>(() => project.Resume(Now.AddDays(1)));

        Assert.Equal("projects.project.not_paused", exception.Code);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void EveryBoardWriteOnAPausedProjectIs422PausedAndChangesNothing()
    {
        var project = CreateWithCleanActivity();
        var added = project.AddStory("Soporte inicial", null, ServiceTypeA, Responsible, Now.AddHours(1));
        project.PullActivity();
        var later = Now.AddDays(1);
        project.Pause(Lina, later);
        var first = project.Stories[0];
        var epic = project.Epics[0];
        var snapshot = project.Stories.Select(story => (story.Key, story.Title, story.Column)).ToArray();
        var epicNames = project.Epics.Select(candidate => candidate.Name).ToArray();
        var lastNumber = project.LastStoryNumber;

        var writes = new Action[]
        {
            () => project.MoveStory(first.Id, StoryColumn.InProgress, false, Responsible, later),
            () => project.MoveStory(first.Id, first.Column, false, Responsible, later),
            () => project.EditStory(first.Id, null, new StoryEdit("Otro título", null, null, null, null, []), Responsible, later),
            () => project.AddStory("Soporte posterior", null, ServiceTypeA, Responsible, later),
            () => project.RemoveStory(added.Id, false, later),
            () => project.AddEpic("Soporte", later),
            () => project.RenameEpic(epic.Id, epic.Name, later),
            () => project.AddOptionalPhase(IntegrationsPhase, Responsible, later),
        };
        foreach (var write in writes)
        {
            var exception = Assert.Throws<ProjectsDomainException>(write);
            Assert.Equal("projects.project.paused", exception.Code);
        }

        Assert.Equal(3, project.Version);
        Assert.Equal(snapshot, project.Stories.Select(story => (story.Key, story.Title, story.Column)));
        Assert.Equal(epicNames, project.Epics.Select(candidate => candidate.Name));
        Assert.Equal(lastNumber, project.LastStoryNumber);
        Assert.Equal(["Integraciones"], project.AvailableOptionalPhases.Select(phase => phase.Name));
        Assert.Empty(project.PullActivity());
    }

    // Tarjeta 804: los dieciséis métodos que escriben el tablero o el tiempo, y el cambio de nombre y responsable.
    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public void EveryBoardWriteOnAFinishedProjectIsFinishedAndChangesNothing(ProjectStatus ending)
    {
        var project = CreateWithCleanActivity();
        var added = project.AddStory("Soporte inicial", null, ServiceTypeA, Responsible, Now.AddHours(1));
        foreach (var story in project.Stories.ToList())
        {
            project.MoveStory(story.Id, StoryColumn.Done, false, Responsible, Now);
        }

        var today = new DateOnly(2026, 12, 19);
        var first = project.Stories[0];
        var epic = project.Epics[0];
        var entry = project.LogTime(first.Id, Lina, new TimeEntryValues(today, 30, null), today, Now);
        var later = Now.AddDays(1);
        Finish(project, ending, today);
        project.PullActivity();
        var version = project.Version;
        var snapshot = project.Stories.Select(story => (story.Key, story.Title, story.Column)).ToArray();

        var writes = new Action[]
        {
            () => project.MoveStory(first.Id, StoryColumn.InProgress, false, Responsible, later),
            () => project.EditStory(first.Id, null, new StoryEdit("Otro título", null, null, null, null, []), Responsible, later),
            () => project.RescheduleStories([new StoryScheduleChange(first.Id, today, today)], Responsible, later),
            () => project.SetStoryDependencies(first.Id, [added.Id], Responsible, later),
            () => project.SetScheduleBaseline(Responsible, later),
            () => project.AddStory("Soporte posterior", null, ServiceTypeA, Responsible, later),
            () => project.RemoveStory(added.Id, false, later),
            () => project.StartTimer(first.Id, Lina, later),
            () => project.LogTime(first.Id, Lina, new TimeEntryValues(today, 10, null), today, later),
            () => project.EditTimeEntry(entry, new TimeEntryValues(today, 45, null), today, later, null),
            () => project.RemoveTimeEntry(entry, null),
            () => project.AddEpic("Soporte", later),
            () => project.AddOptionalPhase(IntegrationsPhase, Responsible, later),
            () => project.RenameEpic(epic.Id, "Otra", later),
            () => project.DeliverEpic(epic.Id, today, "Marta Ruiz", null, Responsible, today, later),
            () => project.RevertEpicDelivery(epic.Id, later),
            () => project.Update("Otro nombre", Developer, later),
        };
        foreach (var write in writes)
        {
            var exception = Assert.Throws<ProjectsDomainException>(write);
            Assert.Equal("projects.project.finished", exception.Code);
        }

        Assert.Equal(version, project.Version);
        Assert.Equal(snapshot, project.Stories.Select(story => (story.Key, story.Title, story.Column)));
        Assert.Equal(30, entry.Minutes);
        Assert.Empty(project.PullActivity());
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public void AFinishedProjectStillSettlesItsTime(ProjectStatus ending)
    {
        var project = Project.CreateBlank(TenantId, "Interno", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);
        var story = project.AddStory("Ajuste", null, ServiceTypeA, Responsible, Now);
        project.MoveStory(story.Id, StoryColumn.Done, false, Responsible, Now);
        var today = new DateOnly(2026, 12, 19);
        var apart = project.LogTime(story.Id, Lina, new TimeEntryValues(today, 30, null), today, Now);
        var claimed = project.LogTime(story.Id, Lina, new TimeEntryValues(today, 15, null), today, Now);
        Finish(project, ending, today);
        var chargeId = Guid.CreateVersion7();

        Assert.True(project.SetTimeEntryBillable(apart, false, null, Now));
        project.ClaimTimeEntry(claimed, chargeId, null, Now);

        Assert.False(apart.Billable);
        Assert.Equal(chargeId, claimed.ChargeId);
    }

    private static void Finish(Project project, ProjectStatus ending, DateOnly today)
    {
        if (ending == ProjectStatus.Closed)
        {
            project.Close(today, null, Lina, false, today, Now);
        }
        else
        {
            project.Cancel("El cliente no sigue", Lina, Now);
        }
    }

    [Fact]
    public void AfterResumingEveryBoardWriteWorksAgain()
    {
        var project = CreateWithCleanActivity();
        var added = project.AddStory("Soporte inicial", null, ServiceTypeA, Responsible, Now.AddHours(1));
        project.PullActivity();
        project.Pause(Lina, Now.AddDays(1));
        project.Resume(Now.AddDays(2));
        var later = Now.AddDays(3);
        var first = project.Stories[0];

        project.MoveStory(first.Id, StoryColumn.InProgress, false, Responsible, later);
        project.EditStory(first.Id, null, new StoryEdit("Otro título", null, null, null, null, []), Responsible, later);
        project.AddStory("Soporte posterior", null, ServiceTypeA, Responsible, later);
        project.RemoveStory(added.Id, false, later);
        project.AddEpic("Soporte", later);
        project.RenameEpic(project.Epics[0].Id, "Descubrimiento ampliado", later);
        project.AddOptionalPhase(IntegrationsPhase, Responsible, later);

        Assert.Equal(StoryColumn.InProgress, first.Column);
        Assert.Equal("Otro título", first.Title);
        Assert.Contains(project.Stories, story => story.Title == "Soporte posterior");
        Assert.DoesNotContain(project.Stories, story => story.Id == added.Id);
        Assert.Contains(project.Epics, epic => epic.Name == "Soporte");
        Assert.Equal("Descubrimiento ampliado", project.Epics[0].Name);
        Assert.Empty(project.AvailableOptionalPhases);
    }

    // Tarjeta 790: el consumo de horas. La agregada en un proyecto con cotización queda fuera del alcance y no cuenta.
    [Fact]
    public void TheProjectHoursCountOnlyTheScope()
    {
        var project = Create();
        var added = project.AddStory("Ajuste", null, ServiceTypeA, Responsible, Now);
        var logged = new Dictionary<Guid, int>
        {
            [project.Stories[0].Id] = 60,
            [project.Stories[3].Id] = 15,
            [added.Id] = 600,
        };

        Assert.Equal(new HoursConsumption(75, 1920), project.HoursOf(logged));

        project.AddOptionalPhase(IntegrationsPhase, Responsible, Now);

        Assert.Equal(new HoursConsumption(75, 2400), project.HoursOf(logged));
    }

    // 0,01 h son 0,6 minutos: cada épica redondea su fase y el proyecto redondea la suma de horas una sola vez (1,2 minutos).
    [Fact]
    public void TheProjectEstimateIsRoundedOnce()
    {
        static QuotedItem Tiny(Guid id) => new(id, "Ajuste", null, ServiceTypeA, [new QuotedEstimate(Developer, 0.01m)]);
        var project = Create(scope: new QuotedScope(
            [
                new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Tiny(WorkshopsItem)]),
                new QuotedPhase(MobilePhase, "App móvil", false, true, [Tiny(AppItem)]),
            ],
            [],
            string.Empty,
            string.Empty));
        var logged = new Dictionary<Guid, int>();

        Assert.Equal(1, project.HoursOf(logged).EstimatedMinutes);
        Assert.Equal([1, 1], project.Epics.Select(epic => project.HoursOf(epic, logged).EstimatedMinutes));
    }

    [Fact]
    public void AnEpicComparesItsStoriesOfTodayWithItsPhase()
    {
        var project = Create();
        var discovery = project.Epics[0];
        var mobile = project.Epics[1];
        var moved = project.Stories[1];
        var logged = new Dictionary<Guid, int> { [project.Stories[0].Id] = 60, [moved.Id] = 30 };

        Assert.Equal(new HoursConsumption(90, 960), project.HoursOf(discovery, logged));

        project.EditStory(moved.Id, null, new StoryEdit(moved.Title, null, mobile.Id, null, null, []), Responsible, Now);

        Assert.Equal(new HoursConsumption(60, 960), project.HoursOf(discovery, logged));
        Assert.Equal(new HoursConsumption(30, 480), project.HoursOf(mobile, logged));
        Assert.Equal(new HoursConsumption(0, null), project.HoursOf(project.AddEpic("Soporte", Now), logged));
    }

    [Fact]
    public void ABlankProjectCountsEveryStoryAndHasNoEstimate()
    {
        var project = Project.CreateBlank(TenantId, "Interno", Responsible, CustomerId, "Verde Esencial S.A.S.", Now);
        var first = project.AddStory("Una", null, ServiceTypeA, Responsible, Now);
        var second = project.AddStory("Otra", null, ServiceTypeA, Responsible, Now);

        var hours = project.HoursOf(new Dictionary<Guid, int> { [first.Id] = 30, [second.Id] = 15 });

        Assert.Equal(new HoursConsumption(45, null), hours);
        Assert.Null(hours.Status);
    }

    [Fact]
    public void UpdatingChangesTheNameAndTheResponsibleAndBumpsTheVersionOnce()
    {
        var project = CreateWithCleanActivity();
        var assigned = project.Stories[0];
        project.EditStory(assigned.Id, Responsible, new StoryEdit(assigned.Title, null, assigned.EpicId, null, null, []), Responsible, Now);
        project.PullActivity();
        var version = project.Version;
        var scope = project.QuotedScope;
        var stories = project.Stories.Select(story => (story.Key, story.Title, story.AssigneeMemberId)).ToArray();
        var later = Now.AddDays(2);

        var changed = project.Update("  Portal 2027  ", Lina, later);

        Assert.Equal([ProjectEditField.Name, ProjectEditField.ResponsibleMember], changed);
        Assert.Equal("Portal 2027", project.Name);
        Assert.Equal(Lina, project.ResponsibleMemberId);
        Assert.Equal(version + 1, project.Version);
        Assert.Equal(later, project.UpdatedAt);
        Assert.Equal(QuotationId, project.QuotationId);
        Assert.Equal("COT-0001", project.QuotationNumber);
        Assert.Equal("Verde Esencial S.A.S.", project.CustomerName);
        Assert.Same(scope, project.QuotedScope);
        Assert.Equal(stories, project.Stories.Select(story => (story.Key, story.Title, story.AssigneeMemberId)));
        Assert.Equal(Responsible, project.Stories[0].AssigneeMemberId);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void UpdatingOneFieldReturnsOnlyThatField()
    {
        Assert.Equal([ProjectEditField.Name], CreateWithCleanActivity().Update("Portal 2027", Responsible, Now.AddDays(1)));
        Assert.Equal(
            [ProjectEditField.ResponsibleMember],
            CreateWithCleanActivity().Update("Portal de pacientes", Lina, Now.AddDays(1)));
        // La comparación es ordinal: cambiar sólo las mayúsculas sí es un cambio.
        Assert.Equal([ProjectEditField.Name], CreateWithCleanActivity().Update("portal de pacientes", Responsible, Now.AddDays(1)));
    }

    [Fact]
    public void UpdatingWithTheSameValuesChangesNothing()
    {
        var project = CreateWithCleanActivity();

        var changed = project.Update("  Portal de pacientes  ", Responsible, Now.AddDays(1));

        Assert.Empty(changed);
        Assert.Equal(1, project.Version);
        Assert.Equal(Now, project.UpdatedAt);
    }

    [Fact]
    public void APausedProjectCanBeUpdated()
    {
        var project = CreateWithCleanActivity();
        var pausedAt = Now.AddDays(1);
        project.Pause(Developer, pausedAt);

        var changed = project.Update("Portal 2027", Lina, Now.AddDays(2));

        Assert.Equal([ProjectEditField.Name, ProjectEditField.ResponsibleMember], changed);
        Assert.Equal(ProjectStatus.Paused, project.Status);
        Assert.Equal(pausedAt, project.PausedAt);
        Assert.Equal(Developer, project.PausedByMemberId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void AnInvalidNameIsRejectedBeforeTouchingAnything(int length)
    {
        var project = CreateWithCleanActivity();

        Assert.ThrowsAny<ArgumentException>(() => project.Update(new string('a', length), Lina, Now.AddDays(1)));

        Assert.Equal("Portal de pacientes", project.Name);
        Assert.Equal(Responsible, project.ResponsibleMemberId);
        Assert.Equal(1, project.Version);
    }
}
