using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Responder y anular una prefactura (spec 2026-12-23, tarjeta 658): el orden de los errores y que un rechazo no audita. Las rutas, el
/// consecutivo y las carreras se prueban contra Postgres (<c>ProjectPreInvoicesApiTests</c>).</summary>
public sealed class ProjectPreInvoiceHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _projects,
        new FakeProjectChargeNumberGenerator(),
        new FakeTimeEntryRepository(),
        _audit,
        new FakeProjectChargeEventPublisher(),
        new FakeProjectBillingCutMarks(),
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        TestChargeComposer.Create(_charges, new FakeProjectsMemberDirectory()),
        TestChargeComposer.PreInvoices(audit: _audit, context: context),
        TestChargeComposer.Gates(),
        TestChargeComposer.PurchaseOrders(_charges, context));

    private RespondProjectPreInvoiceHandler Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        return new(context, new FakeTenantModules(), _projects, Writer(context), new RespondProjectPreInvoiceValidator());
    }

    private Task<ProjectChargeDto> RespondAsync(Guid projectId, Guid chargeId, long version, string? answer = "Accepted", params string[] permissions) =>
        Handler(permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions).HandleAsync(
            new RespondProjectPreInvoiceCommand(Tenant, projectId, chargeId, version, new RespondProjectPreInvoiceRequest(answer, null)),
            CancellationToken.None);

    private Project Blank()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        return project;
    }

    private ProjectCharge Marked(Project project)
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(charge);
        return charge;
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Blank();
        var charge = Marked(project);
        var missing = Guid.CreateVersion7();

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RespondAsync(missing, missing, 9, "nope", ProjectsPermissions.Manage));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => RespondAsync(missing, missing, 9, "nope"));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() => RespondAsync(missing, missing, 9));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => RespondAsync(project.Id, missing, 9));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => RespondAsync(project.Id, charge.Id, 9));
        var closed = await Assert.ThrowsAsync<ProjectsDomainException>(() => RespondAsync(project.Id, charge.Id, 1));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.project.not_found", noProject.Code);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.pre_invoice.closed", closed.Code);
    }

    [Fact]
    public async Task ARejectedChangeIsNotAudited()
    {
        var project = Blank();
        var charge = Marked(project);

        await Assert.ThrowsAsync<ProjectsDomainException>(() => RespondAsync(project.Id, charge.Id, 1));

        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }
}
