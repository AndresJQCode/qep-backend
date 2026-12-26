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
    private static readonly Guid Ana = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-000000000a03");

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

    private ProjectChargeKey Key => new(Tenant, _project.Id, _charge.Id);

    private Task MarkAsync(DateTimeOffset? issuedAt = null) =>
        Service().MarkInvoicedAsync(Key, Number, issuedAt ?? Now, CancellationToken.None);

    private ProjectCharge Stored => _charges.Stored.Single();

    public static TheoryData<string> EveryOperation => ["access", "version", "marked", "releasable", "mark", "release", "confirmed"];

    private static Task RunAsync(ProjectChargeElectronicInvoicing service, string operation, ProjectChargeKey key) => operation switch
    {
        "access" => service.EnsureAccessAsync(key, CancellationToken.None),
        "version" => service.GetVersionAsync(key, CancellationToken.None),
        "confirmed" => service.IsConfirmedAsync(key, CancellationToken.None),
        "marked" => service.IsMarkedAsync(key, Number, CancellationToken.None),
        "releasable" => service.EnsureCanReleaseInvoiceAsync(key, Number, CancellationToken.None),
        "mark" => service.MarkInvoicedAsync(key, Number, Now, CancellationToken.None),
        _ => service.ReleaseInvoiceAsync(key, Number, CancellationToken.None),
    };

    [Theory]
    [MemberData(nameof(EveryOperation))]
    public async Task WithoutTheBillingPermissionItIsDenied(string operation)
    {
        var noPermission = Service(new FakeExecutionContext(Tenant));
        var otherTenant = Service(new FakeExecutionContext(OtherTenant, ProjectsPermissions.BillingManage));

        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(noPermission, operation, Key));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(otherTenant, operation, Key));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [MemberData(nameof(EveryOperation))]
    public async Task AMissingProjectOrChargeIsNotFound(string operation)
    {
        var project = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => RunAsync(Service(), operation, Key with { ProjectId = Guid.CreateVersion7() }));
        var charge = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => RunAsync(Service(), operation, Key with { ChargeId = Guid.CreateVersion7() }));

        Assert.Equal("projects.project.not_found", project.Code);
        Assert.Equal("projects.charge.not_found", charge.Code);
    }

    [Fact]
    public async Task TheDateIsTheDayOfTheCompany()
    {
        await MarkAsync(new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 12, 23), Stored.InvoiceIssuedOn);
        Assert.Equal(ProjectInvoiceSource.Electronic, Stored.InvoiceSource);
        Assert.True(await Service().IsMarkedAsync(Key, Number, CancellationToken.None));
        Assert.False(await Service().IsMarkedAsync(Key, "FV-1-999", CancellationToken.None));
        Assert.Equal(2, await Service().GetVersionAsync(Key, CancellationToken.None));
    }

    // Reenviar una factura sólo pregunta esto (tarjeta 753): confirmado sí; facturado o anulado, no.
    [Fact]
    public async Task OnlyAConfirmedChargeIsConfirmed()
    {
        Assert.True(await Service().IsConfirmedAsync(Key, CancellationToken.None));

        await MarkAsync();
        Assert.False(await Service().IsConfirmedAsync(Key, CancellationToken.None));

        await Service().ReleaseInvoiceAsync(Key, Number, CancellationToken.None);
        Stored.Void(
            "Se marcó por error", new ProjectInvoiceGate(false, false, new HashSet<Guid>(), new HashSet<Guid>()), Now);
        Assert.False(await Service().IsConfirmedAsync(Key, CancellationToken.None));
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

    // Tarjeta 817: el responsable que se congela es el del proyecto al marcar.
    [Fact]
    public async Task TheMarkTakesTheResponsibleOfTheProject()
    {
        _project.Update(_project.Name, Ana, Now);

        await MarkAsync();

        Assert.Equal(Ana, Stored.InvoicedResponsibleMemberId);
    }

    [Fact]
    public async Task TheRetryReadsTheResponsibleAgain()
    {
        _project.Update(_project.Name, Ana, Now);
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
            var changed = FakeProjectRepository.Snapshot(_project);
            changed.Update(changed.Name, Beto, Now);
            _projects.Stored[0] = changed;
        };

        await MarkAsync();

        Assert.Equal(2, attempts);
        Assert.Equal(Beto, Stored.InvoicedResponsibleMemberId);
    }

    [Fact]
    public async Task MarkingAndReleasingAuditTheResponsibleByNameOnly()
    {
        _project.Update(_project.Name, Ana, Now);

        await MarkAsync();
        await Service().ReleaseInvoiceAsync(Key, Number, CancellationToken.None);

        Assert.Equal(2, _audit.ChangedFields.Count);
        Assert.Equal(["status", "invoiceNumber", "invoiceIssuedOn", "invoiceSource", "invoicedResponsibleMemberId"], _audit.ChangedFields[0]);
        Assert.All(_audit.ChangedFields, fields =>
        {
            Assert.Contains("invoicedResponsibleMemberId", fields);
            Assert.DoesNotContain(Ana.ToString(), fields);
        });
    }

    [Fact]
    public async Task ASecondLostVersionIsThrown()
    {
        _unitOfWork.OnSave = () => throw new RequestConcurrencyException("concurrency.conflict", "Changed.");
        _unitOfWork.OnDiscard = () =>
        {
            _charges.Stored[0] = ProjectCharge.Mark(
                Tenant, _project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
                new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);
            typeof(ProjectCharge).GetProperty(nameof(ProjectCharge.Id))!.SetValue(_charges.Stored[0], _charge.Id);
        };

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => MarkAsync());

        Assert.Equal(ProjectChargeStatus.Confirmed, Stored.Status);
    }

    [Fact]
    public async Task ReleasingAuditsAndRepeatingDoesNot()
    {
        await MarkAsync();

        await Service().ReleaseInvoiceAsync(Key, Number, CancellationToken.None);
        await Service().ReleaseInvoiceAsync(Key, Number, CancellationToken.None);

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
            () => Service().EnsureCanReleaseInvoiceAsync(Key, Number, CancellationToken.None));

        Assert.Equal("projects.charge.paid", error.Code);
    }
}
