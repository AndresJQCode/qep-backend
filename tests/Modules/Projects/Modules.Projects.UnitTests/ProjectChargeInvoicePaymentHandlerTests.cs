using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 635), pasos 4 y 5: la factura a mano y el pago de un cobro. El reloj, la auditoría y la base son dobles de
/// borde; los esperados son literales: la siembra de la 631 (Anticipo 4000000, Entrega de Descubrimiento 5000000), la factura <c>FV-1024</c>
/// del 2026-12-20 y el pago del 2026-12-21. Los cobros se marcan por el handler de la 633 y se facturan y pagan por los de esta rebanada.</summary>
public sealed class ProjectChargeInvoicePaymentHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly IssuedOn = new(2026, 12, 20);
    private static readonly DateOnly PaidOn = new(2026, 12, 21);
    private static readonly string[] BillingOnly = [ProjectsPermissions.BillingManage];

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private static FakeExecutionContext Context() => new(Tenant, BillingOnly);

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _numbers,
        _audit,
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        new ProjectChargeComposer(_charges, _members));

    private ChargeProjectMilestoneHandler MarkHandler()
    {
        var context = Context();
        return new(
            context, new FakeTenantModules(), _projects, new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP")), Writer(context));
    }

    private SetProjectChargeInvoiceHandler InvoiceHandler()
    {
        var context = Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new SetProjectChargeInvoiceValidator());
    }

    private RemoveProjectChargeInvoiceHandler RemoveInvoiceHandler()
    {
        var context = Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new RemoveProjectChargeInvoiceValidator());
    }

    private Project ProjectWithPlan()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", "Approval", null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", "PhaseDelivery", null, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m)),
            ],
            null);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    private Task<ProjectChargeDto> MarkAsync(Project project, Guid milestoneId = default) =>
        MarkHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, milestoneId == default ? AdvanceId : milestoneId), CancellationToken.None);

    private Task<ProjectChargeDto> InvoiceAsync(Project project, ProjectChargeDto charge, string number = "FV-1024") =>
        InvoiceHandler().HandleAsync(
            new SetProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new SetProjectChargeInvoiceRequest(number, IssuedOn)),
            CancellationToken.None);

    [Fact]
    public async Task InvoicingAChargeShowsItsInvoiceAndIsAudited()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);

        var invoiced = await InvoiceAsync(project, marked, "  FV-1024  ");

        Assert.Equal("Invoiced", invoiced.Status);
        Assert.Equal(new ProjectChargeInvoiceDto("FV-1024", IssuedOn), invoiced.Invoice);
        Assert.Null(invoiced.Payment);
        Assert.Equal(2, invoiced.Version);
        Assert.Equal(marked.Id, invoiced.Id);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal((Tenant, "projects.charge.invoice_set", "charge", marked.Id.ToString(), "success"), _audit.Entries[1]);
        // Nombres de campos, nunca el número ni las fechas.
        Assert.All(_audit.ChangedFields[1], field => Assert.Matches("^[a-zA-Z]+$", field));
        Assert.DoesNotContain("FV-1024", _audit.ChangedFields[1]);
    }

    [Fact]
    public async Task TheSameInvoiceAgainIsNotAudited()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        var savesBefore = _unitOfWork.Saves;

        var again = await InvoiceAsync(project, invoiced);
        var corrected = await InvoiceAsync(project, again, "FV-1025");

        // Repetir los mismos valores responde 200 con la misma versión; corregir el número sube la versión.
        Assert.Equal(2, again.Version);
        Assert.Equal("FV-1025", corrected.Invoice!.Number);
        Assert.Equal(3, corrected.Version);
        // La repetición no guarda ni audita: de las dos llamadas sólo la corrección guarda.
        Assert.Equal(savesBefore + 1, _unitOfWork.Saves);
        Assert.Equal(
            ["projects.charge.created", "projects.charge.invoice_set", "projects.charge.invoice_set"],
            _audit.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public async Task RemovingTheInvoiceLeavesTheChargeConfirmedAndIsAudited()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));

        var confirmed = await RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, invoiced.Id, invoiced.Version, new RemoveProjectChargeInvoiceRequest("  Número mal digitado  ")),
            CancellationToken.None);

        Assert.Equal("Confirmed", confirmed.Status);
        Assert.Null(confirmed.Invoice);
        Assert.Equal(3, confirmed.Version);
        var stored = Assert.Single(_charges.Stored);
        Assert.Equal("Número mal digitado", stored.InvoiceRemovedReason);
        Assert.Equal(Now, stored.InvoiceRemovedAt);
        Assert.Equal((Tenant, "projects.charge.invoice_removed", "charge", invoiced.Id.ToString(), "success"), _audit.Entries[^1]);
        // El motivo se guarda en el cobro y nunca viaja a la auditoría.
        Assert.DoesNotContain("Número mal digitado", _audit.ChangedFields[^1]);
        Assert.All(_audit.ChangedFields[^1], field => Assert.Matches("^[a-zA-Z]+$", field));
    }

    [Fact]
    public async Task TheInvoiceOfAPaidChargeIsNotRemoved()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        var charge = Assert.Single(_charges.Stored);
        charge.SetPayment(PaidOn, null, new DateOnly(2026, 12, 22), Now);
        var entriesBefore = _audit.Entries.Count;

        var onRemove = await Assert.ThrowsAsync<ProjectsDomainException>(() => RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new RemoveProjectChargeInvoiceRequest("Número mal digitado")),
            CancellationToken.None));
        var onSet = await Assert.ThrowsAsync<ProjectsDomainException>(() => InvoiceHandler().HandleAsync(
            new SetProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new SetProjectChargeInvoiceRequest("FV-1025", IssuedOn)),
            CancellationToken.None));

        Assert.Equal("projects.charge.paid", onRemove.Code);
        Assert.Equal("projects.charge.paid", onSet.Code);
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(entriesBefore, _audit.Entries.Count);
        Assert.Equal(invoiced.Id, charge.Id);
    }
}
