using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El envío de la prefactura (spec 2026-12-23, tarjeta 659): el orden de los errores, el cliente sin correo y un guardado que falla
/// después de que el correo salió. El enlace, el deshacer y las carreras se prueban contra Postgres
/// (<c>SendProjectPreInvoiceApiTests</c>).</summary>
public sealed class SendProjectPreInvoiceHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsCustomerLookup _customers = new();
    private readonly FakeProjectPreInvoiceEmail _email = new();
    private readonly FakeProjectPreInvoiceLinkRepository _links = new();

    private SendProjectPreInvoiceHandler Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        var sender = new ProjectPreInvoiceSender(
            new FakeClock(Now),
            context,
            _unitOfWork,
            _charges,
            _links,
            _audit,
            _customers,
            new FakeProjectsTenantDirectory(),
            _email,
            new FakeProjectPreInvoiceUrls(),
            TestChargeComposer.Create(_charges, new FakeProjectsMemberDirectory()),
            NullLogger<ProjectPreInvoiceSender>.Instance);
        return new(context, new FakeTenantModules(), _projects, sender, new SendProjectPreInvoiceValidator());
    }

    private Task<ProjectChargeDto> SendAsync(Guid projectId, Guid chargeId, long version, string? note = null, params string[] permissions) =>
        Handler(permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions).HandleAsync(
            new SendProjectPreInvoiceCommand(Tenant, projectId, chargeId, version, new SendProjectPreInvoiceRequest(note)),
            CancellationToken.None);

    private Project Blank()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        return project;
    }

    private void Customer(string? email) =>
        _customers.Customers[ClientId] = new ProjectsCustomerFacts(ClientId, "Verde Esencial S.A.S.", true, null, null, email);

    private ProjectCharge Marked(Project project, long number = 1)
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, number, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(charge);
        return charge;
    }

    private ProjectCharge Generated(Project project, ProjectBillingAccount? account, long number = 1)
    {
        var charge = Marked(project, number);
        charge.GeneratePreInvoice(number, new ProjectBillingPayee(Company, account), true, Now);
        return charge;
    }

    private static ProjectBillingAccount Account => new("Bancolombia", "100", "COP");

    [Fact]
    public async Task WithoutItsOwnNoteTheEmailCarriesTheOneOfTheCharge()
    {
        var project = Blank();
        Customer("cliente@verde.co");
        var charge = ProjectCharge.StartOutOfScopeDraft(Tenant, project.Id, 1, "Fuera del alcance cotizado", "COP", null, Now);
        charge.SetClientNote("Filtro por sede", Now);
        var line = new ChargeDraftLine(
            new ClaimedHour(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Filtro", null, MemberId, new DateOnly(2026, 12, 10), 60, null),
            Guid.CreateVersion7(), "Desarrollo", 100m, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, 100m, Late: false, Included: true);
        charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(100m, 100m, 0m, 19m), 0m),
            new ProjectChargeIssuer(Company, "QCode S.A.S.", true), advanceChargeId: null, Now);
        charge.GeneratePreInvoice(1, new ProjectBillingPayee(Company, Account), false, Now);
        _charges.Stored.Add(charge);

        var sent = await SendAsync(project.Id, charge.Id, charge.Version);
        await SendAsync(project.Id, charge.Id, sent.Version, "Con una propia");

        Assert.Equal(["Filtro por sede", "Con una propia"], _email.Sent.Select(email => email.Note));
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Blank();
        var none = Marked(project, 1);
        var withoutAccount = Generated(project, null, 2);
        var sending = Generated(project, Account, 3);
        sending.SendPreInvoice(Guid.CreateVersion7(), Now);
        var ready = Generated(project, Account, 4);
        var missing = Guid.CreateVersion7();
        var tooLong = new string('a', 501);

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => SendAsync(missing, missing, 9, tooLong, ProjectsPermissions.Manage));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SendAsync(missing, missing, 9, tooLong));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SendAsync(missing, missing, 9));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SendAsync(project.Id, missing, 9));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SendAsync(project.Id, none.Id, 9));
        var closed = await Assert.ThrowsAsync<ProjectsDomainException>(() => SendAsync(project.Id, none.Id, none.Version));
        var noAccount = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => SendAsync(project.Id, withoutAccount.Id, withoutAccount.Version));
        // Mientras sale otro envío, quien trae la versión anterior recibe la de versión vieja; quien está al día, la del envío en curso.
        var staleWhileSending = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => SendAsync(project.Id, sending.Id, sending.Version - 1));
        var inProgress = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SendAsync(project.Id, sending.Id, sending.Version));
        var noEmail = await Assert.ThrowsAsync<ProjectsDomainException>(() => SendAsync(project.Id, ready.Id, ready.Version));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.project.not_found", noProject.Code);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.pre_invoice.closed", closed.Code);
        Assert.Equal("projects.pre_invoice.billing_account_required", noAccount.Code);
        Assert.Equal("concurrency.conflict", staleWhileSending.Code);
        Assert.Equal("projects.pre_invoice.send_in_progress", inProgress.Code);
        Assert.Equal("projects.pre_invoice.customer_email_required", noEmail.Code);
        Assert.Empty(_email.Sent);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task ACustomerWithoutEmailIsNotSent(string? email)
    {
        var project = Blank();
        var charge = Generated(project, Account);
        Customer(email);

        var failure = await Assert.ThrowsAsync<ProjectsDomainException>(() => SendAsync(project.Id, charge.Id, charge.Version));

        Assert.Equal("projects.pre_invoice.customer_email_required", failure.Code);
        Assert.Empty(_email.Sent);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnAcceptedEmailIsNotReportedAsFailedWhenClosingTheSendFails()
    {
        var project = Blank();
        var charge = Generated(project, Account);
        Customer("compras@verde.co");
        _unitOfWork.OnSave = () =>
        {
            if (_unitOfWork.Saves == 2)
            {
                throw new InvalidOperationException("The database is down.");
            }
        };

        var response = await SendAsync(project.Id, charge.Id, charge.Version);

        Assert.Equal("Sent", response.PreInvoice!.Status);
        Assert.Equal(Now, response.PreInvoice.SentAt);
        Assert.Equal("compras@verde.co", Assert.Single(_email.Sent).ToAddress);
    }
}
