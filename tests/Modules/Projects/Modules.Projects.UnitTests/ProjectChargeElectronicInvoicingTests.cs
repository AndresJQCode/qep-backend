using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Lo que Facturación electrónica puede hacerle a un cobro (tarjeta 677): autorizado, auditado y con un reintento si la versión
/// choca. El reloj, la auditoría y la base son dobles de borde.</summary>
public sealed class ProjectChargeElectronicInvoicingTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private const string Number = "FV-1-123";

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly Project _project;
    private readonly ProjectCharge _charge;

    public ProjectChargeElectronicInvoicingTests()
    {
        _project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            Guid.CreateVersion7(),
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            Now);
        _projects.Add(_project);
        _charge = ProjectCharge.Mark(
            Tenant, _project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(_charge);
    }

    private ProjectChargeElectronicInvoicing Service(FakeExecutionContext? context = null) => new(
        context ?? new FakeExecutionContext(Tenant, ProjectsPermissions.BillingManage),
        new FakeTenantModules(),
        _projects,
        _charges,
        _unitOfWork,
        _audit,
        new FakeClock(Now),
        new FakeTenantClock(Now));

    private Task MarkAsync(DateTimeOffset? issuedAt = null) =>
        Service().MarkInvoicedAsync(Tenant, _project.Id, _charge.Id, Number, issuedAt ?? Now, CancellationToken.None);

    private ProjectCharge Stored => _charges.Stored.Single();

    public static TheoryData<string> EveryOperation => ["access", "version", "marked", "releasable", "mark", "release"];

    private static Task RunAsync(ProjectChargeElectronicInvoicing service, string operation, Guid projectId, Guid chargeId) => operation switch
    {
        "access" => service.EnsureAccessAsync(Tenant, projectId, chargeId, CancellationToken.None),
        "version" => service.GetVersionAsync(Tenant, projectId, chargeId, CancellationToken.None),
        "marked" => service.IsMarkedAsync(Tenant, projectId, chargeId, Number, CancellationToken.None),
        "releasable" => service.EnsureCanReleaseInvoiceAsync(Tenant, projectId, chargeId, Number, CancellationToken.None),
        "mark" => service.MarkInvoicedAsync(Tenant, projectId, chargeId, Number, Now, CancellationToken.None),
        _ => service.ReleaseInvoiceAsync(Tenant, projectId, chargeId, Number, CancellationToken.None),
    };

    [Theory]
    [MemberData(nameof(EveryOperation))]
    public async Task WithoutTheBillingPermissionItIsDenied(string operation)
    {
        var noPermission = Service(new FakeExecutionContext(Tenant));
        var otherTenant = Service(new FakeExecutionContext(OtherTenant, ProjectsPermissions.BillingManage));

        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(noPermission, operation, _project.Id, _charge.Id));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(otherTenant, operation, _project.Id, _charge.Id));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [MemberData(nameof(EveryOperation))]
    public async Task AMissingProjectOrChargeIsNotFound(string operation)
    {
        var project = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => RunAsync(Service(), operation, Guid.CreateVersion7(), _charge.Id));
        var charge = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => RunAsync(Service(), operation, _project.Id, Guid.CreateVersion7()));

        Assert.Equal("projects.project.not_found", project.Code);
        Assert.Equal("projects.charge.not_found", charge.Code);
    }

    [Fact]
    public async Task TheDateIsTheDayOfTheCompany()
    {
        await MarkAsync(new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 12, 23), Stored.InvoiceIssuedOn);
        Assert.Equal(ProjectInvoiceSource.Electronic, Stored.InvoiceSource);
        Assert.True(await Service().IsMarkedAsync(Tenant, _project.Id, _charge.Id, Number, CancellationToken.None));
        Assert.False(await Service().IsMarkedAsync(Tenant, _project.Id, _charge.Id, "FV-1-999", CancellationToken.None));
        Assert.Equal(2, await Service().GetVersionAsync(Tenant, _project.Id, _charge.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ALostVersionIsRetriedOnce()
    {
        var loaded = FakeProjectChargeRepository.Snapshot(Stored);
        var attempts = 0;
        _unitOfWork.OnSave = () =>
        {
            if (++attempts == 1)
            {
                throw new RequestConcurrencyException("concurrency.conflict", "Changed.");
            }
        };
        _unitOfWork.OnDiscard = () =>
        {
            _charges.Stored[0] = loaded;
            _audit.Entries.Clear();
        };

        await MarkAsync();

        Assert.Equal(2, attempts);
        Assert.Equal(ProjectChargeStatus.Invoiced, Stored.Status);
        Assert.Equal("projects.charge.invoice_set", Assert.Single(_audit.Entries).Action);
    }

    [Fact]
    public async Task ASecondLostVersionIsThrown()
    {
        var discards = 0;
        _unitOfWork.OnSave = () => throw new RequestConcurrencyException("concurrency.conflict", "Changed.");
        _unitOfWork.OnDiscard = () =>
        {
            discards++;
            _charges.Stored[0] = ProjectCharge.Mark(
                Tenant, _project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
                new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);
            typeof(ProjectCharge).GetProperty(nameof(ProjectCharge.Id))!.SetValue(_charges.Stored[0], _charge.Id);
        };

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => MarkAsync());

        Assert.Equal(2, discards);
    }

    [Fact]
    public async Task ReleasingAuditsAndRepeatingDoesNot()
    {
        await MarkAsync();

        await Service().ReleaseInvoiceAsync(Tenant, _project.Id, _charge.Id, Number, CancellationToken.None);
        await Service().ReleaseInvoiceAsync(Tenant, _project.Id, _charge.Id, Number, CancellationToken.None);

        Assert.Equal(ProjectChargeStatus.Confirmed, Stored.Status);
        Assert.Equal(
            ["projects.charge.invoice_set", "projects.charge.invoice_removed"], _audit.Entries.Select(entry => entry.Action));
        Assert.Equal(2, _unitOfWork.Saves);
    }

    [Fact]
    public async Task APaidChargeCannotBeReleased()
    {
        await MarkAsync();
        Stored.SetPayment(new DateOnly(2026, 12, 23), null, new DateOnly(2026, 12, 23), Now);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => Service().EnsureCanReleaseInvoiceAsync(Tenant, _project.Id, _charge.Id, Number, CancellationToken.None));

        Assert.Equal("projects.charge.paid", error.Code);
    }
}
