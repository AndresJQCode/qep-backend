using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 802): la entrega de una fase (<c>PhaseDelivery</c>) en el agregado. «Hoy» es el 2026-12-22.</summary>
public sealed class ProjectEpicDeliveryTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid ServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);
    private static readonly DateOnly Today = new(2026, 12, 22);

    private static QuotedItem Item(string text) =>
        new(Guid.CreateVersion7(), text, null, ServiceType, [new QuotedEstimate(Developer, 2m)]);

    private static Project Quotation(params QuotedItem[] looseItems) =>
        QuotationOf(looseItems, new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres"), Item("Mapa")]));

    private static Project QuotationOf(params QuotedPhase[] phases) => QuotationOf([], phases);

    private static Project QuotationOf(QuotedItem[] looseItems, params QuotedPhase[] phases) =>
        Project.CreateFromQuotation(
            TenantId, "Portal de pacientes", Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(phases, looseItems, string.Empty, string.Empty),
            null, Now);

    private static Project Blank() =>
        Project.CreateBlank(TenantId, "Interno", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);

    private static Guid Discovery(Project project) => project.Epics.Single(epic => epic.SourcePhaseId == DiscoveryPhase).Id;

    private static ProjectEpic EpicOf(Project project, Guid epicId) => project.Epics.Single(epic => epic.Id == epicId);

    private static List<Guid> StoriesOf(Project project, Guid epicId) =>
        project.Stories.Where(story => story.EpicId == epicId).OrderBy(story => story.Number).Select(story => story.Id).ToList();

    private static ProjectStory Add(Project project, Guid? epicId, string title = "Extra") =>
        project.AddStory(title, epicId, ServiceType, Responsible, Now);

    private static void Move(Project project, Guid storyId, StoryColumn column) =>
        project.MoveStory(storyId, column, advancePending: false, Responsible, Now);

    private static void Finish(Project project, Guid epicId)
    {
        foreach (var story in StoriesOf(project, epicId))
        {
            Move(project, story, StoryColumn.Done);
        }
    }

    // La fase «Descubrimiento» de un proyecto cotizado con sus dos historias hechas.
    private static (Project Project, Guid EpicId) DonePhase()
    {
        var project = Quotation();
        var epicId = Discovery(project);
        Finish(project, epicId);
        return (project, epicId);
    }

    private static void Deliver(Project project, Guid epicId, DateOnly? acceptedOn = null) =>
        project.DeliverEpic(epicId, acceptedOn ?? Today, "Marta Ruiz", "Acta firmada", Lina, Today, Later);

    [Fact]
    public void ADoneEpicIsDelivered()
    {
        var (project, epicId) = DonePhase();
        project.PullActivity();
        var version = project.Version;

        project.DeliverEpic(epicId, Today, "  Marta Ruiz  ", "  Acta firmada  ", Lina, Today, Later);

        var epic = EpicOf(project, epicId);
        Assert.True(epic.IsDelivered);
        Assert.Equal(new PhaseDelivery(Today, "Marta Ruiz", "Acta firmada", Lina, Later), epic.Delivery);
        Assert.Equal(version + 1, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void ABlankNoteIsNoNote()
    {
        var (project, epicId) = DonePhase();

        project.DeliverEpic(epicId, Today, "Marta Ruiz", "   ", null, Today, Later);

        var delivery = EpicOf(project, epicId).Delivery;
        Assert.NotNull(delivery);
        Assert.Null(delivery.Note);
        Assert.Null(delivery.RecordedByMemberId);
    }

    public enum Board
    {
        WithoutStories,
        InScopeOpen,
        InScopeDoneAndOutOfScopeOpen,
        OnlyOutOfScopeOpen,
        OnlyOutOfScopeDone,
        BlankProjectDone,
        QuotedStoriesOpenElsewhere,
    }

    private static (Project Project, Guid EpicId) Arrange(Board board)
    {
        if (board == Board.BlankProjectDone)
        {
            var blank = Blank();
            var own = blank.AddEpic("Soporte", Now).Id;
            Move(blank, Add(blank, own).Id, StoryColumn.Done);
            return (blank, own);
        }

        var project = Quotation();
        if (board is Board.QuotedStoriesOpenElsewhere)
        {
            var discovery = Discovery(project);
            var other = project.AddEpic("Nueva", Now).Id;
            foreach (var quoted in project.Stories.Where(story => story.EpicId == discovery).ToList())
            {
                project.EditStory(quoted.Id, null, Edit(quoted.Title, other), Responsible, Now);
            }

            Move(project, Add(project, discovery).Id, StoryColumn.Done);
            return (project, discovery);
        }

        if (board is Board.InScopeOpen)
        {
            var discovery = Discovery(project);
            Move(project, StoriesOf(project, discovery)[0], StoryColumn.Done);
            return (project, discovery);
        }

        if (board is Board.InScopeDoneAndOutOfScopeOpen)
        {
            var discovery = Discovery(project);
            Finish(project, discovery);
            Add(project, discovery);
            return (project, discovery);
        }

        var epicId = project.AddEpic("Nueva", Now).Id;
        if (board is Board.OnlyOutOfScopeOpen)
        {
            Move(project, Add(project, epicId, "Hecha").Id, StoryColumn.Done);
            Add(project, epicId, "Abierta");
        }
        else if (board is Board.OnlyOutOfScopeDone)
        {
            Move(project, Add(project, epicId, "Hecha").Id, StoryColumn.Done);
        }

        return (project, epicId);
    }

    [Theory]
    [InlineData(Board.WithoutStories, false)]
    [InlineData(Board.InScopeOpen, false)]
    [InlineData(Board.InScopeDoneAndOutOfScopeOpen, true)]
    [InlineData(Board.OnlyOutOfScopeOpen, false)]
    [InlineData(Board.OnlyOutOfScopeDone, true)]
    [InlineData(Board.BlankProjectDone, true)]
    [InlineData(Board.QuotedStoriesOpenElsewhere, false)]
    public void WhichStoriesHoldTheDelivery(Board board, bool delivers)
    {
        var (project, epicId) = Arrange(board);
        var version = project.Version;

        Assert.Equal(delivers, project.CanDeliverEpic(EpicOf(project, epicId)));

        if (delivers)
        {
            Deliver(project, epicId);
            Assert.True(EpicOf(project, epicId).IsDelivered);
            return;
        }

        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));
        Assert.Equal("projects.epic.stories_open", error.Code);
        Assert.Empty(error.FieldErrors);
        Assert.Equal(version, project.Version);
        Assert.Null(EpicOf(project, epicId).Delivery);
    }

    [Fact]
    public void AnEpicWithoutStoriesSaysSo()
    {
        var (project, epicId) = Arrange(Board.WithoutStories);

        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));

        Assert.Equal("The epic has no stories to deliver.", error.Message);
    }

    [Fact]
    public void AQuotedPhaseWithoutQuotedStoriesSaysSo()
    {
        var project = QuotationOf(new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, []));
        var epicId = Discovery(project);
        Move(project, Add(project, epicId).Id, StoryColumn.Done);

        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));

        Assert.Equal("The quoted phase has no quoted stories to deliver.", error.Message);
    }

    private static ProjectStory Story(Project project, string title) => project.Stories.Single(story => story.Title == title);

    private static void MoveToEpic(Project project, ProjectStory story, Guid? epicId) =>
        project.EditStory(story.Id, null, Edit(story.Title, epicId), Responsible, Now);

    // Spec 2026-12-27 (tarjeta 832), CA-1: lo cotizado de la fase cuenta aunque la historia ya no esté en ella.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AQuotedStoryMovedOutStillHoldsItsPhase(bool toAnotherEpic)
    {
        var project = Quotation();
        var epicId = Discovery(project);
        var map = Story(project, "Mapa");
        Move(project, Story(project, "Talleres").Id, StoryColumn.Done);
        MoveToEpic(project, map, toAnotherEpic ? project.AddEpic("Nueva", Now).Id : null);
        var version = project.Version;

        Assert.False(project.CanDeliverEpic(EpicOf(project, epicId)));
        Assert.Equal([map], project.OpenStoriesOfDelivery(EpicOf(project, epicId)));
        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));
        Assert.Equal("projects.epic.stories_open", error.Code);
        Assert.Equal("Stories that count for this delivery are not done: HU-2.", error.Message);
        Assert.Empty(error.FieldErrors);
        Assert.Equal(version, project.Version);
        Assert.Null(EpicOf(project, epicId).Delivery);

        Move(project, map.Id, StoryColumn.Done);
        Deliver(project, epicId);
        Assert.True(EpicOf(project, epicId).IsDelivered);
    }

    [Fact]
    public void APhaseWhoseStoriesAreDoneElsewhereIsDelivered()
    {
        var (project, epicId) = DonePhase();
        var other = project.AddEpic("Nueva", Now).Id;
        MoveToEpic(project, Story(project, "Talleres"), other);
        MoveToEpic(project, Story(project, "Mapa"), other);

        Assert.Empty(StoriesOf(project, epicId));
        Assert.True(project.CanDeliverEpic(EpicOf(project, epicId)));
        Deliver(project, epicId);
        Assert.True(EpicOf(project, epicId).IsDelivered);
    }

    [Fact]
    public void AForeignQuotedStoryInsideHoldsBothPhases()
    {
        var project = QuotationOf(
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres")]),
            new QuotedPhase(Guid.CreateVersion7(), "App", false, true, [Item("Login"), Item("Perfil")]));
        var first = Discovery(project);
        var second = project.Epics.Single(epic => epic.Id != first).Id;
        var profile = Story(project, "Perfil");
        Finish(project, first);
        Finish(project, second);
        Move(project, profile.Id, StoryColumn.InProgress);
        MoveToEpic(project, profile, first);

        Assert.False(project.CanDeliverEpic(EpicOf(project, first)));
        Assert.False(project.CanDeliverEpic(EpicOf(project, second)));

        Move(project, profile.Id, StoryColumn.Done);
        Assert.True(project.CanDeliverEpic(EpicOf(project, first)));
        Assert.True(project.CanDeliverEpic(EpicOf(project, second)));
    }

    [Fact]
    public void AnAddedOptionalPhaseFollowsTheSameRule()
    {
        var phaseId = Guid.CreateVersion7();
        var project = QuotationOf(
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres")]),
            new QuotedPhase(phaseId, "Soporte", true, false, [Item("Mesa de ayuda")]));
        var epicId = project.AddOptionalPhase(phaseId, Responsible, Now).Id;
        var story = Story(project, "Mesa de ayuda");
        MoveToEpic(project, story, Discovery(project));

        Assert.False(project.CanDeliverEpic(EpicOf(project, epicId)));

        Move(project, story.Id, StoryColumn.Done);
        Assert.True(project.CanDeliverEpic(EpicOf(project, epicId)));
    }

    [Fact]
    public void AnOutOfScopeStoryElsewhereDoesNotHoldThePhase()
    {
        var (project, epicId) = DonePhase();
        Add(project, project.AddEpic("Nueva", Now).Id, "En otra épica");
        Add(project, null, "Sin épica");

        Assert.True(project.CanDeliverEpic(EpicOf(project, epicId)));
        Assert.Empty(project.OpenStoriesOfDelivery(EpicOf(project, epicId)));
    }

    [Fact]
    public void TheOpenStoriesAreListedByNumber()
    {
        var project = Quotation();
        var epicId = Discovery(project);
        var workshops = Story(project, "Talleres");
        var map = Story(project, "Mapa");
        MoveToEpic(project, workshops, null);

        Assert.Equal([workshops, map], project.OpenStoriesOfDelivery(EpicOf(project, epicId)));
        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));
        Assert.Equal("Stories that count for this delivery are not done: HU-1, HU-2.", error.Message);

        Move(project, workshops.Id, StoryColumn.Done);
        Move(project, map.Id, StoryColumn.Done);
        Deliver(project, epicId);
        Move(project, map.Id, StoryColumn.InProgress);
        Assert.Empty(project.OpenStoriesOfDelivery(EpicOf(project, epicId)));
    }

    [Fact]
    public void AFutureDateIsRejected()
    {
        var (project, epicId) = DonePhase();
        var version = project.Version;

        var error = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId, new DateOnly(2026, 12, 23)));

        Assert.Equal("validation.failed", error.Code);
        Assert.Equal("AcceptedOn", Assert.Single(error.FieldErrors).Key);
        Assert.Equal(version, project.Version);
        Assert.Null(EpicOf(project, epicId).Delivery);

        Move(project, StoriesOf(project, epicId)[0], StoryColumn.InProgress);
        var open = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId, new DateOnly(2026, 12, 23)));
        Assert.Equal("projects.epic.stories_open", open.Code);
    }

    [Fact]
    public void APausedProjectNeitherDeliversNorReverts()
    {
        var (project, epicId) = DonePhase();
        project.Pause(null, Now);

        var deliver = Assert.Throws<ProjectsDomainException>(() => Deliver(project, epicId));
        var revert = Assert.Throws<ProjectsDomainException>(() => project.RevertEpicDelivery(epicId, Later));

        Assert.Equal("projects.project.paused", deliver.Code);
        Assert.Equal("projects.project.paused", revert.Code);
    }

    [Fact]
    public void RevertingClearsTheDelivery()
    {
        var (project, epicId) = DonePhase();
        Deliver(project, epicId);
        var version = project.Version;

        Assert.True(project.RevertEpicDelivery(epicId, Later));

        Assert.Null(EpicOf(project, epicId).Delivery);
        Assert.False(EpicOf(project, epicId).IsDelivered);
        Assert.Equal(version + 1, project.Version);

        Assert.False(project.RevertEpicDelivery(epicId, Later));
        Assert.Equal(version + 1, project.Version);

        Deliver(project, epicId);
        Assert.True(EpicOf(project, epicId).IsDelivered);
    }

    private static StoryEdit Edit(string title, Guid? epicId) => new(title, null, epicId, null, null, []);

    private static void AssertAlreadyDelivered(ProjectsDomainException error)
    {
        Assert.Equal("projects.epic.already_delivered", error.Code);
        Assert.Equal("EpicId", Assert.Single(error.FieldErrors).Key);
    }

    [Fact]
    public void ANewStoryInADeliveredPhaseIsOutOfScope()
    {
        var (project, epicId) = DonePhase();
        Deliver(project, epicId);

        var story = Add(project, epicId);

        Assert.True(story.OutOfScope);
        Assert.True(EpicOf(project, epicId).IsDelivered);
    }

    [Fact]
    public void ABlankProjectRejectsANewStoryInADeliveredEpic()
    {
        var (project, epicId) = Arrange(Board.BlankProjectDone);
        Deliver(project, epicId);
        var (version, stories, number) = (project.Version, project.Stories.Count, project.LastStoryNumber);

        var error = Assert.Throws<ProjectsDomainException>(() => Add(project, epicId));

        AssertAlreadyDelivered(error);
        Assert.Equal((version, stories, number), (project.Version, project.Stories.Count, project.LastStoryNumber));
    }

    [Fact]
    public void AnInScopeStoryDoesNotMoveIntoADeliveredPhase()
    {
        var project = Quotation(Item("Capacitación"));
        var epicId = Discovery(project);
        Finish(project, epicId);
        Deliver(project, epicId);
        var loose = project.Stories.Single(story => story.EpicId is null);
        Move(project, loose.Id, StoryColumn.Done);
        var version = project.Version;

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditStory(loose.Id, null, Edit("Otro título", epicId), Responsible, Later));

        AssertAlreadyDelivered(error);
        Assert.Equal(("Capacitación", null, version), (loose.Title, loose.EpicId, project.Version));

        var extra = Add(project, null);
        project.EditStory(extra.Id, null, Edit("Extra", epicId), Responsible, Later);
        Assert.Equal(epicId, extra.EpicId);

        var own = project.Stories.First(story => story.EpicId == epicId && !story.OutOfScope);
        project.EditStory(own.Id, null, Edit("Talleres con el cliente", epicId), Responsible, Later);
        Assert.Equal("Talleres con el cliente", own.Title);
    }

    // La fase entregada, con «Mapa» ya fuera de ella: en otra épica o sin épica.
    private static (Project Project, Guid EpicId, ProjectStory Story) LeftADeliveredPhase(bool toAnotherEpic)
    {
        var (project, epicId) = DonePhase();
        Deliver(project, epicId);
        var map = Story(project, "Mapa");
        MoveToEpic(project, map, toAnotherEpic ? project.AddEpic("Nueva", Now).Id : null);
        return (project, epicId, map);
    }

    // Spec 2026-12-27 (tarjeta 832), CA-2.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADoneStoryReturnsToTheDeliveredPhaseItWasBornIn(bool fromAnotherEpic)
    {
        var (project, epicId, map) = LeftADeliveredPhase(fromAnotherEpic);
        var delivery = EpicOf(project, epicId).Delivery;
        var version = project.Version;
        project.PullActivity();

        var changed = project.EditStory(map.Id, null, Edit("Mapa", epicId), Responsible, Later);

        Assert.Equal([StoryEditField.Epic], changed);
        Assert.Equal(epicId, map.EpicId);
        Assert.Equal(version + 1, project.Version);
        Assert.Equal(StoryActivityKind.Edited, Assert.Single(project.PullActivity()).Kind);
        Assert.Equal(delivery, EpicOf(project, epicId).Delivery);
    }

    [Fact]
    public void AnOpenStoryDoesNotReturnToItsDeliveredPhase()
    {
        var (project, epicId, map) = LeftADeliveredPhase(toAnotherEpic: false);
        Move(project, map.Id, StoryColumn.InProgress);
        var version = project.Version;

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditStory(map.Id, null, Edit("Otro título", epicId), Responsible, Later));

        AssertAlreadyDelivered(error);
        Assert.Equal(["Esa fase ya se entregó. Termina la historia antes de devolverla."], error.FieldErrors["EpicId"]);
        Assert.Equal(("Mapa", null, version), (map.Title, map.EpicId, project.Version));

        Move(project, map.Id, StoryColumn.Done);
        project.EditStory(map.Id, null, Edit("Mapa", epicId), Responsible, Later);
        Assert.Equal(epicId, map.EpicId);
    }

    [Fact]
    public void ADoneStoryOfAnotherPhaseDoesNotEnterADeliveredPhase()
    {
        var project = QuotationOf(
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true, [Item("Talleres")]),
            new QuotedPhase(Guid.CreateVersion7(), "App", false, true, [Item("Login")]));
        var first = Discovery(project);
        var login = Story(project, "Login");
        Finish(project, first);
        Move(project, login.Id, StoryColumn.Done);
        Deliver(project, first);

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditStory(login.Id, null, Edit("Login", first), Responsible, Later));

        AssertAlreadyDelivered(error);
        Assert.Equal(["Esa fase ya se entregó."], error.FieldErrors["EpicId"]);
        Assert.NotEqual(first, login.EpicId);
    }

    [Fact]
    public void ABlankProjectStoryDoesNotReturnToItsDeliveredEpic()
    {
        var (project, epicId) = Arrange(Board.BlankProjectDone);
        Deliver(project, epicId);
        var story = project.Stories.Single();
        MoveToEpic(project, story, null);

        var error = Assert.Throws<ProjectsDomainException>(
            () => project.EditStory(story.Id, null, Edit(story.Title, epicId), Responsible, Later));

        AssertAlreadyDelivered(error);
        Assert.Null(story.EpicId);
    }

    [Fact]
    public void LaterChangesKeepTheDelivery()
    {
        var (project, epicId) = DonePhase();
        Deliver(project, epicId);
        var delivery = EpicOf(project, epicId).Delivery;
        var story = project.Stories.First(candidate => candidate.EpicId == epicId);

        Move(project, story.Id, StoryColumn.InProgress);
        project.EditStory(story.Id, null, Edit(story.Title, null), Responsible, Later);
        project.RenameEpic(epicId, "Diagnóstico", Later);

        Assert.Null(story.EpicId);
        Assert.Equal(delivery, EpicOf(project, epicId).Delivery);
    }

    [Fact]
    public void ADeliveredEpicIsNotDeliveredTwice()
    {
        var (project, epicId) = DonePhase();
        Deliver(project, epicId);

        Assert.Throws<InvalidOperationException>(() => Deliver(project, epicId));
    }
}
