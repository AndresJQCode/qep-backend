using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (proyecto en blanco), paso 3: el orden de los errores, la foto del nombre del cliente y la auditoría. Los
/// puertos hacia otros módulos son dobles (borde); el repositorio de proyectos es el de memoria.</summary>
public sealed class CreateBlankProjectHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid CustomerId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly string[] Manager = [ProjectsPermissions.Read, ProjectsPermissions.Manage];

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsCustomerLookup _customers = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();

    private CreateBlankProjectHandler Handler(params string[] permissions) => new(
        new FakeExecutionContext(Tenant, permissions.Length == 0 ? Manager : permissions),
        new FakeTenantModules(),
        new FakeClock(DateTimeOffset.UtcNow),
        _customers,
        _members,
        _projects,
        _unitOfWork,
        _audit,
        new CreateBlankProjectValidator(),
        TestBoardComposer.Create(new FakeExecutionContext(Tenant, permissions.Length == 0 ? Manager : permissions), _members));

    private void KnownCustomerAndEligibleWalter(bool customerActive = true)
    {
        _customers.Customers[CustomerId] = new ProjectsCustomerFacts(CustomerId, "Verde Esencial S.A.S.", customerActive, null, null, null);
        _members.Eligible.Add(new ProjectsMember(Walter, "Walter Trabajador", "walter@example.com"));
        _members.Names[Walter] = "Walter Trabajador";
    }

    private static CreateBlankProjectCommand Command(string? name = "Mantenimiento del portal", Guid? customerId = null, Guid? responsible = null) =>
        new(Tenant, new CreateBlankProjectRequest(name, customerId, responsible ?? Walter));

    private void AssertNothingHappened()
    {
        Assert.Empty(_projects.Stored);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMissingCustomerIsCustomerRequired(bool emptyGuid)
    {
        KnownCustomerAndEligibleWalter();

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            Handler().HandleAsync(Command(customerId: emptyGuid ? Guid.Empty : null), CancellationToken.None));

        Assert.Equal("projects.project.customer_required", error.Code);
        Assert.Equal(["CustomerId"], error.FieldErrors.Keys);
        AssertNothingHappened();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnknownOrInactiveCustomerIsCustomerNotFound(bool knownButInactive)
    {
        KnownCustomerAndEligibleWalter(customerActive: !knownButInactive);
        var asked = knownButInactive ? CustomerId : Guid.Parse("01900000-0000-7000-8000-000000000f99");

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            Handler().HandleAsync(Command(customerId: asked), CancellationToken.None));

        Assert.Equal("projects.project.customer_not_found", error.Code);
        Assert.Equal(["CustomerId"], error.FieldErrors.Keys);
        AssertNothingHappened();
    }

    [Fact]
    public async Task AResponsibleWhoCannotWorkIsNotEligible()
    {
        KnownCustomerAndEligibleWalter();
        var ada = Guid.Parse("01900000-0000-7000-8000-000000000a03");

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            Handler().HandleAsync(Command(customerId: CustomerId, responsible: ada), CancellationToken.None));

        Assert.Equal("projects.project.responsible_not_eligible", error.Code);
        Assert.Equal(["ResponsibleMemberId"], error.FieldErrors.Keys);
        AssertNothingHappened();
    }

    [Fact]
    public async Task TheNameIsCheckedBeforeTheCustomer()
    {
        KnownCustomerAndEligibleWalter();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            Handler().HandleAsync(Command(name: "", customerId: null), CancellationToken.None));

        Assert.Equal(["Name"], error.Errors.Select(failure => failure.PropertyName));
        AssertNothingHappened();
    }

    [Fact]
    public async Task ABlankProjectKeepsTheCustomerNameAndIsAudited()
    {
        KnownCustomerAndEligibleWalter();

        var board = await Handler().HandleAsync(Command(customerId: CustomerId), CancellationToken.None);

        Assert.Null(board.QuotationId);
        Assert.Null(board.QuotationNumber);
        Assert.Equal("Verde Esencial S.A.S.", board.CustomerName);
        Assert.Equal("Mantenimiento del portal", board.Name);
        Assert.Equal("Walter Trabajador", board.ResponsibleName);
        Assert.Empty(board.Epics);
        Assert.Empty(board.Stories);
        Assert.Equal(board.Id, Assert.Single(_projects.Stored).Id);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.project.created", "project", board.Id.ToString(), "success"), entry);
        Assert.Equal(["name", "customerId", "responsibleMemberId"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task WithoutProjectsManageItIsForbidden()
    {
        KnownCustomerAndEligibleWalter();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(ProjectsPermissions.Read).HandleAsync(Command(customerId: CustomerId), CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
        AssertNothingHappened();
    }
}
