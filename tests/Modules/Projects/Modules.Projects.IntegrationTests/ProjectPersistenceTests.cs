using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que el repositorio guarda y lee de un proyecto (spec 2026-12-19). Aquí lo guardado es lo que se prueba: ida y vuelta por la
/// interfaz del repositorio y el 409 que sale del índice único por cotización.</summary>
public sealed class ProjectPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly Guid ServiceTypeA = Guid.Parse("01900000-0000-7000-8000-000000000e01");

    private static QuotedItem Item(string id, string text, Guid? serviceType) =>
        new(Guid.Parse(id), text, null, serviceType, [new QuotedEstimate(Developer, 8m)]);

    internal static QuotedScope SampleScope() => new(
        [
            new QuotedPhase(DiscoveryPhase, "Descubrimiento", false, true,
                [Item("01900000-0000-7000-8000-000000000d01", "Talleres con el cliente", ServiceTypeA), Item("01900000-0000-7000-8000-000000000d02", "Mapa de procesos", ServiceTypeA)]),
            new QuotedPhase(MobilePhase, "App móvil", true, true, [Item("01900000-0000-7000-8000-000000000d03", "App iOS y Android", null)]),
            new QuotedPhase(IntegrationsPhase, "Integraciones", true, false, [Item("01900000-0000-7000-8000-000000000d04", "Conector con el ERP", null)]),
        ],
        [Item("01900000-0000-7000-8000-000000000d05", "Capacitación", null)],
        "El cliente aporta el contenido.",
        "No incluye hosting.");

    internal static Project NewProject(Guid tenant, Guid quotationId, string name = "Portal de pacientes") =>
        Project.CreateFromQuotation(
            tenant,
            name,
            Responsible,
            new ProjectQuotationOrigin(quotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            SampleScope(),
            DateTimeOffset.UtcNow);

    internal static async Task SaveAsync(IServiceProvider services, Project project)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectRepository>().Add(project);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AProjectRoundTripsWithItsEpicsStoriesAndQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var saved = NewProject(Tenant, Guid.CreateVersion7());

        await SaveAsync(factory.Services, saved);

        await using var scope = factory.Services.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Tenant, saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(found);
        Assert.Equal(saved.Name, found.Name);
        Assert.Equal(ProjectStatus.Active, found.Status);
        Assert.Equal(1, found.Version);
        Assert.Equal(saved.QuotationNumber, found.QuotationNumber);
        Assert.Equal(saved.CustomerName, found.CustomerName);
        Assert.Equal(
            saved.Epics.Select(epic => (epic.Id, epic.Name, epic.Position, epic.SourcePhaseId)),
            found.Epics.OrderBy(epic => epic.Position).Select(epic => (epic.Id, epic.Name, epic.Position, epic.SourcePhaseId)));
        Assert.Equal(
            saved.Stories.Select(story => (story.Number, story.Title, story.Column, story.SourceItemId, story.ServiceTypeId, story.EpicId)),
            found.Stories.OrderBy(story => story.Number).Select(story => (story.Number, story.Title, story.Column, story.SourceItemId, story.ServiceTypeId, story.EpicId)));
        Assert.Equal(saved.QuotedScope, found.QuotedScope);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(OtherTenantId), saved.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FindIdForQuotationGivesTheProjectOfThatQuotationOnlyInItsTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var quotationId = Guid.CreateVersion7();
        var saved = NewProject(Tenant, quotationId);
        await SaveAsync(factory.Services, saved);

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal(saved.Id, await repository.FindIdForQuotationAsync(Tenant, quotationId, cancellationToken));
        Assert.Null(await repository.FindIdForQuotationAsync(Guid.Parse(OtherTenantId), quotationId, cancellationToken));
        Assert.Null(await repository.FindIdForQuotationAsync(Tenant, Guid.CreateVersion7(), cancellationToken));
    }

    [Fact]
    public async Task ASecondProjectForTheSameQuotationIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var quotationId = Guid.CreateVersion7();
        await SaveAsync(factory.Services, NewProject(Tenant, quotationId));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveAsync(factory.Services, NewProject(Tenant, quotationId, "Otro")));

        Assert.Equal("projects.project.quotation_has_project", conflict.Code);
    }
}
