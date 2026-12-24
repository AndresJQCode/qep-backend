using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Agregar y quitar historias y crear y renombrar épicas desde el agregado (spec 2026-12-19, rebanada 3): la clave HU-n no se
/// reutiliza, la versión sube sólo cuando algo cambia y las reglas de borrado fallan antes de tocar nada. Los esperados son los
/// literales del seed (HU-5, HU-6, posiciones), no lo que calcula el agregado.</summary>
public sealed class ProjectBoardWritesTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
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
    private static readonly Guid UnknownEpic = Guid.Parse("01900000-0000-7000-8000-000000000f99");

    private const string NewStoryTitle = "Integración con la pasarela de pagos";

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

    private static Project Create()
    {
        var project = Project.CreateFromQuotation(
            TenantId,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            Scope(),
            Lina,
            Now);
        project.PullActivity();
        return project;
    }

    private static Guid MobileEpic(Project project) => project.Epics.Single(epic => epic.Name == "App móvil").Id;

    private static void AssertFieldError(ProjectsDomainException exception, string code, string field)
    {
        Assert.Equal(code, exception.Code);
        Assert.Equal([field], exception.FieldErrors.Keys);
    }

    [Fact]
    public void ANewStoryInAQuotationProjectIsOutOfScopeWithItsServiceType()
    {
        var project = Create();

        var story = project.AddStory(NewStoryTitle, MobileEpic(project), ServiceTypeA, Lina, Later);

        Assert.Equal("HU-5", story.Key);
        Assert.Equal(StoryColumn.ToDo, story.Column);
        Assert.True(story.OutOfScope);
        Assert.Equal(ServiceTypeA, story.ServiceTypeId);
        Assert.Null(story.SourceItemId);
        Assert.Equal(MobileEpic(project), story.EpicId);
        Assert.Equal(NewStoryTitle, story.Title);
        Assert.Equal(1, project.OutOfScopeCount);
        Assert.Equal(2, project.Version);
        Assert.Equal(Later, project.UpdatedAt);
        Assert.Equal(5, project.LastStoryNumber);
        var created = Assert.Single(project.PullActivity());
        Assert.Equal(StoryActivityKind.Created, created.Kind);
        Assert.Equal(story.Id, created.StoryId);
        Assert.Equal(Lina, created.ActorMemberId);
        Assert.Equal(1, created.Ordinal);
    }

    [Fact]
    public void ANewStoryInAQuotationProjectWithoutServiceTypeIsServiceTypeRequired()
    {
        var project = Create();

        var failure = Assert.Throws<ProjectsDomainException>(
            () => project.AddStory(NewStoryTitle, null, null, Lina, Later));

        AssertFieldError(failure, "projects.story.service_type_required", "ServiceTypeId");
        Assert.Equal(1, project.Version);
        Assert.Equal(4, project.Stories.Count);
        Assert.Empty(project.PullActivity());
    }

    private static Project CreateBlankProject()
    {
        var project = Project.CreateBlank(TenantId, "Soporte mensual", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        project.PullActivity();
        return project;
    }

    [Fact]
    public void ANewStoryInABlankProjectKeepsItsServiceTypeWithoutTheMark()
    {
        var project = CreateBlankProject();

        var story = project.AddStory(NewStoryTitle, null, ServiceTypeA, Lina, Later);

        Assert.Equal("HU-1", story.Key);
        Assert.Equal(ServiceTypeA, story.ServiceTypeId);
        Assert.False(story.OutOfScope);
        Assert.Equal(0, project.OutOfScopeCount);
    }

    [Fact]
    public void ANewStoryInABlankProjectWithoutServiceTypeIsServiceTypeRequired()
    {
        var project = CreateBlankProject();

        var failure = Assert.Throws<ProjectsDomainException>(
            () => project.AddStory(NewStoryTitle, null, null, Lina, Later));

        AssertFieldError(failure, "projects.story.service_type_required", "ServiceTypeId");
        Assert.Equal(1, project.Version);
        Assert.Empty(project.Stories);
        Assert.Equal(0, project.LastStoryNumber);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void AnEpicOfAnotherProjectIsEpicNotFoundWhenAdding()
    {
        var project = Create();

        var failure = Assert.Throws<ProjectsDomainException>(
            () => project.AddStory(NewStoryTitle, UnknownEpic, ServiceTypeA, Lina, Later));

        AssertFieldError(failure, "projects.story.epic_not_found", "EpicId");
        Assert.Equal(1, project.Version);
        Assert.Equal(4, project.Stories.Count);
        Assert.Equal(4, project.LastStoryNumber);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void RemovingAScopeStoryIsFromQuotedScope()
    {
        var project = Create();
        var scopeStory = project.Stories.Single(story => story.Key == "HU-1");

        var failure = Assert.Throws<ProjectsDomainException>(() => project.RemoveStory(scopeStory.Id, false, Later));

        Assert.Equal("projects.story.from_quoted_scope", failure.Code);
        Assert.False(project.CanRemoveStory(scopeStory));
        Assert.Equal(1, project.Version);
        Assert.Equal(4, project.Stories.Count);
        Assert.Empty(project.PullRemovedStoryIds());
    }

    [Fact]
    public void RemovingAStoryWithTimeIsHasTime()
    {
        var project = Create();
        var added = project.AddStory(NewStoryTitle, null, ServiceTypeA, Lina, Now);

        var failure = Assert.Throws<ProjectsDomainException>(() => project.RemoveStory(added.Id, true, Later));

        Assert.Equal("projects.story.has_time", failure.Code);
        Assert.True(project.CanRemoveStory(added));
        Assert.Contains(project.Stories, story => story.Id == added.Id);
        Assert.Equal(2, project.Version);
        Assert.Empty(project.PullRemovedStoryIds());
    }

    [Fact]
    public void RemovingAnAddedStoryNeverReusesItsNumber()
    {
        var project = Create();
        var first = project.AddStory(NewStoryTitle, null, ServiceTypeA, Lina, Now);
        Assert.Equal("HU-5", first.Key);

        project.RemoveStory(first.Id, false, Later);

        Assert.Equal([first.Id], project.PullRemovedStoryIds());
        Assert.Empty(project.PullRemovedStoryIds());
        Assert.DoesNotContain(project.Stories, story => story.Id == first.Id);
        var second = project.AddStory("Otra historia", null, ServiceTypeA, Lina, Later);
        Assert.Equal("HU-6", second.Key);

        project.RemoveStory(second.Id, false, Later);
        var third = project.AddStory("Una más", null, ServiceTypeA, Lina, Later);

        Assert.Equal("HU-7", third.Key);
        Assert.Equal(7, project.LastStoryNumber);
    }

    [Fact]
    public void ANewEpicGoesLastAndARenameKeepsItsPlace()
    {
        var project = Create();

        var epic = project.AddEpic("Soporte posterior", Later);

        Assert.Equal(3, epic.Position);
        Assert.Null(epic.SourcePhaseId);
        Assert.Equal("Soporte posterior", epic.Name);
        Assert.Equal(2, project.Version);

        var mobile = project.Epics.Single(candidate => candidate.Name == "App móvil");
        Assert.True(project.RenameEpic(mobile.Id, "App móvil y tablet", Later.AddHours(1)));

        Assert.Equal("App móvil y tablet", mobile.Name);
        Assert.Equal(2, mobile.Position);
        Assert.Equal(3, project.Version);

        Assert.False(project.RenameEpic(mobile.Id, "  App móvil y tablet  ", Later.AddHours(2)));

        Assert.Equal(3, project.Version);
        Assert.Equal(Later.AddHours(1), project.UpdatedAt);
    }

    [Fact]
    public void AnEpicNameOrStoryTitleOutOfRangeIsRejected()
    {
        var project = Create();
        var mobile = MobileEpic(project);

        Assert.Throws<ArgumentException>(() => project.AddEpic(string.Empty, Later));
        Assert.Throws<ArgumentException>(() => project.AddEpic(new string('e', 201), Later));
        Assert.Throws<ArgumentException>(() => project.RenameEpic(mobile, new string('e', 201), Later));
        Assert.Throws<ArgumentException>(() => project.AddStory(string.Empty, null, ServiceTypeA, Lina, Later));
        Assert.Throws<ArgumentException>(() => project.AddStory(new string('t', 2001), null, ServiceTypeA, Lina, Later));
        Assert.Equal(1, project.Version);
        Assert.Equal(2, project.Epics.Count);
        Assert.Equal(4, project.Stories.Count);
    }
}
